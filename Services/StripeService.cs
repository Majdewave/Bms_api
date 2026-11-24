using Stripe;
using Stripe.Checkout;
using Clienta.Api.Data;
using Clienta.Api.Models;
using Clienta.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace Clienta.Api.Services;

public interface IStripeService
{
    Task<string> CreateCheckoutSessionAsync(Guid tenantId, PlanType planType, BillingCycle billingCycle);
    Task<string> CreateBillingPortalSessionAsync(string customerId, string returnUrl);
    Task ChangePlanAsync(Guid tenantId, PlanType newPlan, BillingCycle newCycle);
    Task HandleWebhookAsync(string json, string stripeSignature);
}

public class StripeService : IStripeService
{
    private readonly AppDbContext _db;
    private readonly IConfiguration _configuration;
    private readonly IEmailService _emailService;
    private readonly IStripeSubscriptionGateway _subscriptionGateway;

    public StripeService(
        AppDbContext db,
        IConfiguration configuration,
        IEmailService emailService,
        IStripeSubscriptionGateway subscriptionGateway)
    {
        _db = db;
        _configuration = configuration;
        _emailService = emailService;
        _subscriptionGateway = subscriptionGateway;
        
        // Set Stripe API key
        StripeConfiguration.ApiKey = _configuration["Stripe:SecretKey"];
    }

    /// <summary>
    /// Change existing subscription plan
    /// - UPGRADE (Basic→Pro or Monthly→Yearly): Immediate with proration
    /// - DOWNGRADE (Pro→Basic or Yearly→Monthly): Scheduled at period end
    /// </summary>
    public async Task ChangePlanAsync(Guid tenantId, PlanType newPlan, BillingCycle newCycle)
    {
        var tenant = await _db.Tenants.FindAsync(tenantId);
        
        if (tenant == null)
            throw new InvalidOperationException("Tenant not found");

        if (tenant.Plan == PlanType.Trial)
            throw new InvalidOperationException("Cannot change plan for trial tenants. Use upgrade endpoint instead.");

        if (string.IsNullOrEmpty(tenant.StripeSubscriptionId))
            throw new InvalidOperationException("No active subscription found");

        // Check if already on this plan
        if (tenant.Plan == newPlan && tenant.BillingCycle == newCycle)
            throw new InvalidOperationException("Already subscribed to this plan");

        // Get new price ID
        var newPriceId = StripePlanResolver.GetPriceId(_configuration, tenant.ProductType, newPlan, newCycle);

        // Get existing subscription from Stripe
        var subscription = await _subscriptionGateway.GetSubscriptionAsync(tenant.StripeSubscriptionId);

        if (subscription == null || subscription.Items.Data.Count == 0)
            throw new InvalidOperationException("Subscription not found in Stripe");

        // Determine if this is an upgrade or downgrade
        bool isUpgrade = IsUpgrade(tenant.Plan, tenant.BillingCycle, newPlan, newCycle);

        SubscriptionUpdateOptions updateOptions;

        if (isUpgrade)
        {
            // UPGRADE: Immediate change with proration
            updateOptions = new SubscriptionUpdateOptions
            {
                Items = new List<SubscriptionItemOptions>
                {
                    new SubscriptionItemOptions
                    {
                        Id = subscription.Items.Data[0].Id,
                        Price = newPriceId
                    }
                },
                ProrationBehavior = "create_prorations" // Charge prorated amount now
            };

            // Update immediately
            await _subscriptionGateway.UpdateSubscriptionAsync(subscription.Id, updateOptions);

            // Update tenant in database
            var planProvider = new PlanProvider();
            var planDef = planProvider.GetPlan(newPlan);

            tenant.Plan = newPlan;
            tenant.BillingCycle = newCycle;
            tenant.UserLimit = planDef.UserLimit;
            tenant.MessageLimit = planDef.MessageLimit;
            
            // Clear any scheduled downgrade
            tenant.ScheduledPlan = null;
            tenant.ScheduledPlanChangeAt = null;
        }
        else
        {
            // Schedule the change on the existing Stripe subscription. The item period end is
            // Stripe's authoritative billing boundary; a local 30-day estimate is not reliable.
            var currentItem = subscription.Items.Data[0];
            var effectiveAt = currentItem.CurrentPeriodEnd;
            if (effectiveAt == default || effectiveAt <= DateTime.UtcNow)
            {
                throw new InvalidOperationException("Stripe did not provide a valid upcoming billing boundary for this subscription.");
            }

            await SchedulePlanChangeAsync(subscription, newPriceId, newCycle, effectiveAt);

            // Keep the active Clienta plan and limits until Stripe reports the target price active.
            tenant.ScheduledPlan = newPlan;
            tenant.BillingCycle = newCycle; // Update cycle now for scheduled change
            tenant.ScheduledPlanChangeAt = effectiveAt;
        }

        await _db.SaveChangesAsync();
    }

    private async Task SchedulePlanChangeAsync(
        Subscription subscription,
        string targetPriceId,
        BillingCycle targetCycle,
        DateTime effectiveAt)
    {
        var schedule = string.IsNullOrWhiteSpace(subscription.ScheduleId)
            ? await _subscriptionGateway.CreateScheduleFromSubscriptionAsync(subscription.Id)
            : await _subscriptionGateway.GetScheduleAsync(subscription.ScheduleId);

        var now = DateTime.UtcNow;
        var currentPhase = schedule.Phases
            .Where(phase => phase.EndDate > now)
            .OrderBy(phase => phase.StartDate)
            .FirstOrDefault();

        if (currentPhase == null || currentPhase.Items.Count == 0)
        {
            throw new InvalidOperationException("Stripe did not return the active subscription schedule phase.");
        }

        var activePriceId = subscription.Items.Data[0].Price?.Id;
        var activeItemIndex = currentPhase.Items.FindIndex(item =>
            string.Equals(item.PriceId, activePriceId, StringComparison.Ordinal));
        if (activeItemIndex < 0)
        {
            throw new InvalidOperationException("The active Stripe price was not present in the current subscription schedule phase.");
        }

        var currentPhaseOptions = CopyPhase(currentPhase);
        currentPhaseOptions.EndDate = effectiveAt;

        var nextPhaseOptions = CopyPhase(currentPhase);
        nextPhaseOptions.StartDate = effectiveAt;
        nextPhaseOptions.EndDate = default;
        nextPhaseOptions.Duration = new SubscriptionSchedulePhaseDurationOptions
        {
            Interval = targetCycle == BillingCycle.Yearly ? "year" : "month",
            IntervalCount = 1
        };
        nextPhaseOptions.ProrationBehavior = "none";
        nextPhaseOptions.Items[activeItemIndex].Price = targetPriceId;
        nextPhaseOptions.Items[activeItemIndex].Plan = null;

        await _subscriptionGateway.UpdateScheduleAsync(schedule.Id, new SubscriptionScheduleUpdateOptions
        {
            EndBehavior = "release",
            ProrationBehavior = "none",
            Phases = new List<SubscriptionSchedulePhaseOptions>
            {
                currentPhaseOptions,
                nextPhaseOptions
            }
        });
    }

    private static SubscriptionSchedulePhaseOptions CopyPhase(SubscriptionSchedulePhase phase)
    {
        return new SubscriptionSchedulePhaseOptions
        {
            AddInvoiceItems = MapIfNotEmpty(phase.AddInvoiceItems, item => new SubscriptionSchedulePhaseAddInvoiceItemOptions
            {
                Price = item.PriceId,
                Quantity = item.Quantity,
                TaxRates = MapIfNotEmpty(item.TaxRates, tax => tax.Id),
                Metadata = CopyIfNotEmpty(item.Metadata)
            }),
            ApplicationFeePercent = phase.ApplicationFeePercent,
            AutomaticTax = phase.AutomaticTax == null ? null : new SubscriptionSchedulePhaseAutomaticTaxOptions
            {
                Enabled = phase.AutomaticTax.Enabled
            },
            BillingCycleAnchor = phase.BillingCycleAnchor,
            BillingThresholds = phase.BillingThresholds == null ? null : new SubscriptionSchedulePhaseBillingThresholdsOptions
            {
                AmountGte = phase.BillingThresholds.AmountGte,
                ResetBillingCycleAnchor = phase.BillingThresholds.ResetBillingCycleAnchor
            },
            CollectionMethod = phase.CollectionMethod,
            Currency = phase.Currency,
            DefaultPaymentMethod = phase.DefaultPaymentMethodId,
            DefaultTaxRates = MapIfNotEmpty(phase.DefaultTaxRates, tax => tax.Id),
            Description = phase.Description,
            Discounts = MapIfNotEmpty(phase.Discounts, discount => new SubscriptionSchedulePhaseDiscountOptions
            {
                Coupon = discount.CouponId,
                Discount = discount.DiscountId,
                PromotionCode = discount.PromotionCodeId
            }),
            EndDate = phase.EndDate,
            InvoiceSettings = phase.InvoiceSettings == null ? null : new SubscriptionSchedulePhaseInvoiceSettingsOptions
            {
                AccountTaxIds = MapIfNotEmpty(phase.InvoiceSettings.AccountTaxIdIds, id => id),
                DaysUntilDue = phase.InvoiceSettings.DaysUntilDue
            },
            Items = phase.Items.Select(item => new SubscriptionSchedulePhaseItemOptions
            {
                BillingThresholds = item.BillingThresholds == null ? null : new SubscriptionSchedulePhaseItemBillingThresholdsOptions
                {
                    UsageGte = item.BillingThresholds.UsageGte
                },
                Discounts = MapIfNotEmpty(item.Discounts, discount => new SubscriptionSchedulePhaseItemDiscountOptions
                {
                    Coupon = discount.CouponId,
                    Discount = discount.DiscountId,
                    PromotionCode = discount.PromotionCodeId
                }),
                Metadata = CopyIfNotEmpty(item.Metadata),
                Price = item.PriceId,
                Quantity = item.Quantity,
                TaxRates = MapIfNotEmpty(item.TaxRates, tax => tax.Id)
            }).ToList(),
            Metadata = CopyIfNotEmpty(phase.Metadata),
            OnBehalfOf = phase.OnBehalfOfId,
            ProrationBehavior = phase.ProrationBehavior,
            StartDate = phase.StartDate,
            TransferData = phase.TransferData == null ? null : new SubscriptionSchedulePhaseTransferDataOptions
            {
                AmountPercent = phase.TransferData.AmountPercent,
                Destination = phase.TransferData.DestinationId
            },
            Trial = phase.TrialEnd.HasValue,
            TrialEnd = phase.TrialEnd
        };
    }

    private static List<TOptions>? MapIfNotEmpty<TSource, TOptions>(
        IEnumerable<TSource>? source,
        Func<TSource, TOptions> map)
    {
        if (source == null)
            return null;

        var mapped = source.Select(map).ToList();
        return mapped.Count == 0 ? null : mapped;
    }

    private static Dictionary<string, string>? CopyIfNotEmpty(IDictionary<string, string>? source) =>
        source == null || source.Count == 0
            ? null
            : new Dictionary<string, string>(source);

    /// <summary>
    /// Determine if a plan change is an upgrade or downgrade
    /// Upgrade: Basic→Pro, Monthly→Yearly
    /// Downgrade: Pro→Basic, Yearly→Monthly
    /// </summary>
    private bool IsUpgrade(PlanType currentPlan, BillingCycle currentCycle, PlanType newPlan, BillingCycle newCycle)
    {
        // Plan tier change
        if (currentPlan != newPlan)
        {
            // Basic(1) → Pro(2) = Upgrade
            // Pro(2) → Basic(1) = Downgrade
            return newPlan > currentPlan;
        }

        // Same plan, billing cycle change
        // Monthly(0) → Yearly(1) = Upgrade
        // Yearly(1) → Monthly(0) = Downgrade
        return newCycle > currentCycle;
    }

    public async Task<string> CreateCheckoutSessionAsync(Guid tenantId, PlanType planType, BillingCycle billingCycle)
    {
        var tenant = await _db.Tenants
            .Include(t => t.Users)
            .FirstOrDefaultAsync(t => t.Id == tenantId);

        if (tenant == null)
            throw new InvalidOperationException("Tenant not found");

        if (planType == PlanType.Trial)
            throw new InvalidOperationException("Cannot create checkout for Trial plan");

        var adminEmail = await _db.Users
            .Where(u => u.TenantId == tenantId && u.Role == "Admin")
            .Select(u => u.Email)
            .FirstOrDefaultAsync();

        if (string.IsNullOrEmpty(adminEmail))
            throw new InvalidOperationException("Admin email not found");

        // Get the correct price ID based on plan and billing cycle
        var priceId = StripePlanResolver.GetPriceId(_configuration, tenant.ProductType, planType, billingCycle);

        var options = new SessionCreateOptions
        {
            CustomerEmail = adminEmail,
            Mode = "subscription",
            LineItems = new List<SessionLineItemOptions>
            {
                new()
                {
                    Price = priceId,
                    Quantity = 1
                }
            },
           // SuccessUrl = $"https://{tenant.Subdomain}.yourapp.com/billing/success?session_id={{CHECKOUT_SESSION_ID}}",
           // CancelUrl = $"https://{tenant.Subdomain}.yourapp.com/billing",
            SuccessUrl = "https://clienta.digitalpenpro.com/success?session_id={CHECKOUT_SESSION_ID}",
            CancelUrl = "https://clienta.digitalpenpro.com/billing",
            ClientReferenceId = tenantId.ToString(),
            Metadata = StripePlanResolver.CreateCheckoutMetadata(tenant, planType, billingCycle)
        };

        var service = new SessionService();
        var session = await service.CreateAsync(options);

        return session.Url;
    }

    public async Task<string> CreateBillingPortalSessionAsync(string customerId, string returnUrl)
    {
        var service = new Stripe.BillingPortal.SessionService();
        var session = await service.CreateAsync(new Stripe.BillingPortal.SessionCreateOptions
        {
            Customer = customerId,
            ReturnUrl = returnUrl
        });

        return session.Url;
    }

    public async Task HandleWebhookAsync(string json, string stripeSignature)
    {
        var webhookSecret = _configuration["Stripe:WebhookSecret"];
        
        try
        {
            var stripeEvent = EventUtility.ConstructEvent(
                json,
                stripeSignature,
                webhookSecret,
                throwOnApiVersionMismatch: false
                );

            Console.WriteLine($"Stripe event received: {stripeEvent.Type}");
            Console.WriteLine($"Stripe EventId: {stripeEvent.Id}");

            //  Idempotency: Check if event already processed
            if (await _db.ProcessedStripeEvents.AnyAsync(e => e.EventId == stripeEvent.Id))
            {
                Console.WriteLine($"Stripe event already processed, skipping: {stripeEvent.Id}");
                return; // Already processed, skip
            }

            PendingCustomerEmail? customerNotification = null;

            // Process the event
            switch (stripeEvent.Type)
            {
                case "checkout.session.completed":
                    customerNotification = await HandleCheckoutSessionCompleted(stripeEvent);
                    break;

                case "customer.subscription.updated":
                    customerNotification = await HandleSubscriptionUpdated(stripeEvent);
                    break;

                case "subscription_schedule.updated":
                case "subscription_schedule.completed":
                    await HandleSubscriptionScheduleUpdated(stripeEvent);
                    break;

                case "customer.subscription.deleted":
                    customerNotification = await HandleSubscriptionDeleted(stripeEvent);
                    break;

                case "invoice.payment_succeeded":
                    await HandleInvoicePaymentSucceeded(stripeEvent);
                    break;

                case "invoice.payment_failed":
                    customerNotification = await HandleInvoicePaymentFailed(stripeEvent);
                    break;

                default:
                    Console.WriteLine($"Unhandled Stripe event type: {stripeEvent.Type}");
                    break;
            }

            // Mark event as processed
            _db.ProcessedStripeEvents.Add(new ProcessedStripeEvent
            {
                EventId = stripeEvent.Id,
                ProcessedAt = DateTime.UtcNow
            });

            await _db.SaveChangesAsync();

            if (customerNotification != null)
            {
                try
                {
                    await _emailService.SendEmailAsync(
                        customerNotification.Email,
                        customerNotification.Subject,
                        customerNotification.HtmlBody);
                }
                catch (Exception emailException)
                {
                    Console.WriteLine($"Stripe customer notification email failed: {emailException.Message}");
                }
            }
        }
        catch (StripeException e)
        {
            throw new InvalidOperationException($"Stripe webhook error: {e.Message}");
        }
    }

    private async Task<PendingCustomerEmail?> HandleCheckoutSessionCompleted(Event stripeEvent)
    {
        var sessionId = stripeEvent.Data.Object switch
        {
            Stripe.Checkout.Session s => s.Id,
            _ => null
        };

        if (sessionId == null)
        {
            Console.WriteLine("❌ Stripe checkout session ID is null");
            return null;
        }

        Console.WriteLine($"Checkout Session ID: {sessionId}");

        // fetch fresh session from Stripe
        var sessionService = new SessionService();
        var session = await sessionService.GetAsync(sessionId);

        if (session == null)
        {
            Console.WriteLine("❌ Stripe checkout session not found when re-fetching");
            return null;
        }

        Console.WriteLine($"PaymentStatus: {session.PaymentStatus}");

        if (!string.Equals(session.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"❌ Stripe checkout payment is not paid. SessionId={session.Id}, PaymentStatus={session.PaymentStatus}");
            return null;
        }

        if (session.Metadata == null)
        {
            Console.WriteLine("❌ Stripe checkout metadata is null");
            return null;
        }

        if (!session.Metadata.TryGetValue("tenant_id", out var tenantIdString))
        {
            Console.WriteLine("❌ Stripe checkout metadata tenant_id missing");
            return null;
        }

        if (!Guid.TryParse(tenantIdString, out var tenantId))
        {
            Console.WriteLine("❌ Stripe checkout metadata tenant_id invalid");
            return null;
        }

        var tenant = await _db.Tenants.FindAsync(tenantId);

        if (tenant == null)
        {
            Console.WriteLine($"❌ Tenant not found for tenant_id: {tenantId}");
            return null;
        }

        PlanType planType;
        BillingCycle billingCycle;
        if (session.Metadata.ContainsKey("product_type"))
        {
            if (!StripePlanResolver.TryResolveClinicCheckout(session.Metadata, tenant.ProductType, out planType, out billingCycle))
            {
                Console.WriteLine("❌ Stripe Clinic checkout metadata does not match the tenant or an allowed Clinic plan");
                return null;
            }
        }
        else
        {
            // Clinic sessions must carry the product marker; unmarked historical/generic sessions
            // remain supported for all non-Clinic tenants.
            if (tenant.ProductType == TenantProductType.Clinic)
            {
                Console.WriteLine("❌ Stripe checkout metadata product_type missing for Clinic tenant");
                return null;
            }

            if (!session.Metadata.TryGetValue("plan_type", out var planTypeStr) || string.IsNullOrWhiteSpace(planTypeStr))
            {
                Console.WriteLine("❌ Stripe checkout metadata plan_type missing");
                return null;
            }

            if (!Enum.TryParse<PlanType>(planTypeStr, true, out planType))
            {
                Console.WriteLine($"❌ Stripe checkout metadata plan_type invalid: {planTypeStr}");
                return null;
            }

            if (!session.Metadata.TryGetValue("billing_cycle", out var billingCycleStr) || string.IsNullOrWhiteSpace(billingCycleStr))
            {
                Console.WriteLine("❌ Stripe checkout metadata billing_cycle missing");
                return null;
            }

            if (!Enum.TryParse<BillingCycle>(billingCycleStr, true, out billingCycle))
            {
                Console.WriteLine($"❌ Stripe checkout metadata billing_cycle invalid: {billingCycleStr}");
                return null;
            }
        }

        Console.WriteLine("✅ Stripe checkout completed");
        Console.WriteLine($"TenantId: {tenantId}");
        Console.WriteLine($"CustomerId: {session.CustomerId}");
        Console.WriteLine($"SubscriptionId: {session.SubscriptionId}");
        Console.WriteLine($"Plan: {planType}");
        Console.WriteLine($"BillingCycle: {billingCycle}");

        // Get plan configuration from PlanProvider
        var planProvider = new PlanProvider();
        var planDef = planProvider.GetPlan(planType);

        tenant.StripeCustomerId = session.CustomerId;
        tenant.StripeSubscriptionId = session.SubscriptionId;
        tenant.Plan = planType;
        tenant.BillingCycle = billingCycle;
        tenant.SubscriptionStatus = SubscriptionStatus.Active;
        tenant.IsSuspended = false;
        tenant.UserLimit = planDef.UserLimit;
        tenant.MessageLimit = planDef.MessageLimit;
        tenant.PaymentGracePeriodEndsAt = null; // Clear grace period

        await _db.SaveChangesAsync();

        PendingCustomerEmail? customerNotification = null;
        var customerEmail = session.CustomerDetails?.Email;
        if (!string.IsNullOrWhiteSpace(customerEmail))
        {
            var content = ClientaCustomerEmailTemplates.BuildSubscriptionActivated(
                tenant.PreferredLanguage,
                planType,
                GetBillingUrl());
            customerNotification = new PendingCustomerEmail(
                customerEmail,
                content.Subject,
                content.HtmlBody);
        }

        try
        {
            await _emailService.SendEmailAsync(
                "Clienta-Support@digitalpenpro.com",
                "New Paid Subscription in Clienta",
                $@"<h2>New Paid Subscription in Clienta</h2>
                <p><strong>Tenant Name:</strong> {tenant.Name}</p>
                <p><strong>Tenant ID:</strong> {tenant.Id}</p>
                <p><strong>Email:</strong> {session.CustomerDetails?.Email}</p>
                <p><strong>Stripe Customer ID:</strong> {session.CustomerId}</p>
                <p><strong>Stripe Subscription ID:</strong> {session.SubscriptionId}</p>
                <p><strong>Plan:</strong> {planType}</p>
                <p><strong>Billing Cycle:</strong> {billingCycle}</p>"
            );
        }
        catch (Exception adminEmailEx)
        {
            Console.WriteLine("⚠️ Admin payment email failed: " + adminEmailEx);
        }

        Console.WriteLine($"✅ Tenant subscription activated: {planType}");
        return customerNotification;
    }

    private async Task<PendingCustomerEmail?> HandleSubscriptionUpdated(Event stripeEvent)
    {
        var subscription = stripeEvent.Data.Object as Subscription;
        if (subscription == null) return null;

        var tenant = await _db.Tenants
            .FirstOrDefaultAsync(t => t.StripeSubscriptionId == subscription.Id);

        if (tenant == null) return null;

        // Event payloads can be delayed or delivered out of order. Confirm the current Stripe
        // subscription price before applying a scheduled plan; the stored date alone is not proof.
        if (tenant.ScheduledPlan.HasValue)
        {
            var currentSubscription = await _subscriptionGateway.GetSubscriptionAsync(subscription.Id);
            ActivateScheduledPlanIfPriceIsActive(tenant, currentSubscription);
        }

        var planBeforeStatusUpdate = tenant.Plan;
        var wasCanceled = tenant.SubscriptionStatus == SubscriptionStatus.Canceled;

        // Map Stripe subscription status to our enum
        tenant.SubscriptionStatus = subscription.Status switch
        {
            "trialing" => SubscriptionStatus.Trialing,
            "active" => SubscriptionStatus.Active,
            "past_due" => SubscriptionStatus.PastDue,
            "canceled" => SubscriptionStatus.Canceled,
            "unpaid" => SubscriptionStatus.Unpaid,
            _ => SubscriptionStatus.Active
        };

        // Suspend if not active/trialing
        tenant.IsSuspended = !(subscription.Status == "active" || subscription.Status == "trialing");

        if (subscription.Status != "canceled" || wasCanceled)
            return null;

        var adminEmail = await GetTenantAdminEmailAsync(tenant.Id);
        if (string.IsNullOrWhiteSpace(adminEmail))
            return null;

        var content = ClientaCustomerEmailTemplates.BuildSubscriptionEnded(
            tenant.PreferredLanguage,
            planBeforeStatusUpdate,
            subscription.EndedAt,
            GetBillingUrl());
        return new PendingCustomerEmail(adminEmail, content.Subject, content.HtmlBody);
    }

    private async Task HandleSubscriptionScheduleUpdated(Event stripeEvent)
    {
        var schedule = stripeEvent.Data.Object as SubscriptionSchedule;
        var subscriptionId = schedule?.SubscriptionId ?? schedule?.Subscription?.Id;
        if (string.IsNullOrWhiteSpace(subscriptionId))
            return;

        var tenant = await _db.Tenants
            .FirstOrDefaultAsync(candidate => candidate.StripeSubscriptionId == subscriptionId);
        if (tenant?.ScheduledPlan == null)
            return;

        var currentSubscription = await _subscriptionGateway.GetSubscriptionAsync(subscriptionId);
        ActivateScheduledPlanIfPriceIsActive(tenant, currentSubscription);
        await _db.SaveChangesAsync();
    }

    private void ActivateScheduledPlanIfPriceIsActive(Tenant tenant, Subscription subscription)
    {
        if (!tenant.ScheduledPlan.HasValue)
            return;

        string targetPriceId;
        try
        {
            targetPriceId = StripePlanResolver.GetPriceId(
                _configuration,
                tenant.ProductType,
                tenant.ScheduledPlan.Value,
                tenant.BillingCycle);
        }
        catch (InvalidOperationException exception)
        {
            Console.WriteLine($"Scheduled Stripe plan price cannot be resolved for tenant {tenant.Id}: {exception.Message}");
            return;
        }

        var targetPriceIsActive = subscription.Items?.Data?.Any(item =>
            string.Equals(item.Price?.Id, targetPriceId, StringComparison.Ordinal)) == true;
        if (!targetPriceIsActive)
            return;

        var planDefinition = new PlanProvider().GetPlan(tenant.ScheduledPlan.Value);
        tenant.Plan = tenant.ScheduledPlan.Value;
        tenant.UserLimit = planDefinition.UserLimit;
        tenant.MessageLimit = planDefinition.MessageLimit;
        tenant.ScheduledPlan = null;
        tenant.ScheduledPlanChangeAt = null;
    }

    private async Task<PendingCustomerEmail?> HandleSubscriptionDeleted(Event stripeEvent)
    {
        var subscription = stripeEvent.Data.Object as Subscription;
        if (subscription == null) return null;

        var tenant = await _db.Tenants
            .FirstOrDefaultAsync(t => t.StripeSubscriptionId == subscription.Id);

        if (tenant == null) return null;

        var wasAlreadyCanceled = tenant.SubscriptionStatus == SubscriptionStatus.Canceled;
        var planAtCancellation = tenant.Plan;
        var adminEmail = await GetTenantAdminEmailAsync(tenant.Id);

        tenant.Plan = PlanType.Trial; // Downgrade to trial
        tenant.SubscriptionStatus = SubscriptionStatus.Canceled;
        tenant.IsSuspended = true; // Suspend account
        tenant.UserLimit = 10;
        tenant.MessageLimit = 100;
        
        if (wasAlreadyCanceled || string.IsNullOrWhiteSpace(adminEmail))
            return null;

        var content = ClientaCustomerEmailTemplates.BuildSubscriptionEnded(
            tenant.PreferredLanguage,
            planAtCancellation,
            subscription.EndedAt,
            GetBillingUrl());

        return new PendingCustomerEmail(adminEmail, content.Subject, content.HtmlBody);
    }

    private async Task HandleInvoicePaymentSucceeded(Event stripeEvent)
    {
        var invoice = stripeEvent.Data.Object as Stripe.Invoice;
        if (invoice == null) return;

        var tenant = await _db.Tenants
            .FirstOrDefaultAsync(t => t.StripeCustomerId == invoice.CustomerId);

        if (tenant == null) return;

        // Payment succeeded - clear grace period and unsuspend
        tenant.SubscriptionStatus = SubscriptionStatus.Active;
        tenant.IsSuspended = false;
        tenant.PaymentGracePeriodEndsAt = null;
        
        await _db.SaveChangesAsync();
    }

    private async Task<PendingCustomerEmail?> HandleInvoicePaymentFailed(Event stripeEvent)
    {
        var invoice = stripeEvent.Data.Object as Stripe.Invoice;
        if (invoice == null) return null;

        var tenant = await _db.Tenants
            .FirstOrDefaultAsync(t => t.StripeCustomerId == invoice.CustomerId);

        if (tenant == null) return null;

        // 🧠 Grace Period: Don't suspend immediately!
        // Give 3 days grace period for payment retry
        if (!tenant.PaymentGracePeriodEndsAt.HasValue)
        {
            tenant.SubscriptionStatus = SubscriptionStatus.GracePeriod;
            tenant.PaymentGracePeriodEndsAt = DateTime.UtcNow.AddDays(3);
            var adminEmail = await GetTenantAdminEmailAsync(tenant.Id);
            if (string.IsNullOrWhiteSpace(adminEmail))
                return null;

            var content = ClientaCustomerEmailTemplates.BuildPaymentFailed(
                tenant.PreferredLanguage,
                tenant.PaymentGracePeriodEndsAt.Value,
                GetBillingUrl());
            return new PendingCustomerEmail(adminEmail, content.Subject, content.HtmlBody);
        }

        return null;
    }

    private Task<string?> GetTenantAdminEmailAsync(Guid tenantId) =>
        _db.Users
            .Where(user => user.TenantId == tenantId && user.Role == "Admin")
            .Select(user => user.Email)
            .FirstOrDefaultAsync();

    private string GetBillingUrl()
    {
        var baseUrl = (_configuration["App:BaseUrl"] ?? "https://clienta.digitalpenpro.com").TrimEnd('/');
        return $"{baseUrl}/billing";
    }

    private sealed record PendingCustomerEmail(string Email, string Subject, string HtmlBody);
}
