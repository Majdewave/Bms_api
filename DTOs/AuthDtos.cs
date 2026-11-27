public record ForgotPasswordRequest(string Email);
public record ResetPasswordRequest(string Token, string NewPassword);
public record LoginRequest(string Email, string Password, bool RememberMe);
public record MembershipSelectionLoginRequest(string SelectionToken, Guid MembershipId);
public record RegisterRequest(
	string Email,
	string FullName,
	string BusinessName,
	string Password,
	string ConfirmPassword,
	string? Phone,
	string? BusinessType,
	string? Language,
	string? TimeZoneId,
	bool AcceptedTerms,
	string? ProductType = null);
