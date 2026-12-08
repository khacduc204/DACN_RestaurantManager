internal static class SandboxSecretConsent
{
    public static string? Validate(bool rotated, bool allowPreviouslyExposed)
    {
        if (rotated == allowPreviouslyExposed)
            throw new InvalidOperationException("Choose exactly one Sandbox secret consent mode.");
        return allowPreviouslyExposed
            ? "WARNING: previously exposed key permitted ONLY for VNPAY Sandbox with synthetic data. NEVER use it for Production."
            : null;
    }
}
