using Clienta.Api.Entities;
using Clienta.Api.Models;

namespace Clienta.Api.Services;

public static class SubscriptionPlanOrdering
{
    public static bool IsUpgrade(
        TenantProductType? productType,
        PlanType currentPlan,
        BillingCycle currentCycle,
        PlanType newPlan,
        BillingCycle newCycle)
    {
        if (currentPlan == newPlan)
            return newCycle > currentCycle;

        return GetRank(productType, newPlan) > GetRank(productType, currentPlan);
    }

    private static int GetRank(TenantProductType? productType, PlanType plan)
    {
        if (productType == TenantProductType.Clinic)
        {
            return plan switch
            {
                PlanType.Trial => 0,
                PlanType.Basic => 10,
                PlanType.Pro => 20,
                PlanType.USImaging => 30,
                PlanType.Enterprise => 40,
                _ => throw new InvalidOperationException($"Unknown plan: {plan}")
            };
        }

        return plan switch
        {
            PlanType.Trial => 0,
            PlanType.Basic => 10,
            PlanType.Pro => 20,
            PlanType.Enterprise => 30,
            _ => throw new InvalidOperationException($"Plan {plan} is not available for this product.")
        };
    }
}
