namespace PulseBoard.SharedKernel;

/// <summary>The data visible to an authenticated workspace. Background processing uses an unrestricted scope.</summary>
public sealed record WorkspaceScope(bool IsRestricted, long? OwnerId, bool IncludeLegacy);
