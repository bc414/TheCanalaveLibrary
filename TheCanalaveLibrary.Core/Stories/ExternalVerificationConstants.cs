namespace TheCanalaveLibrary.Core;

/// <summary>
/// The lengths of the external-account columns, and of the rejection reason both verification tiers
/// store: the entities, the reject form and the writes' checks read them here.
/// </summary>
public static class ExternalVerificationConstants
{
    public const int MaxProfileUrlLength = 2048;
    public const int MaxHandleLength = 128;
    public const int MaxRejectionReasonLength = 512;
}
