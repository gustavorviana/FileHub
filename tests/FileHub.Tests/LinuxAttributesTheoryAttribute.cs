namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Theory]</c> for Linux extended attributes and access control
/// lists. It needs Linux and a temp folder whose file system holds both,
/// optionally a second volume, and optionally a temp folder that refuses a
/// large attribute the second volume takes. Otherwise it is reported as
/// skipped, not as passed.
/// </summary>
public sealed class LinuxAttributesTheoryAttribute : TheoryAttribute
{
    public LinuxAttributesTheoryAttribute(bool needsSecondVolume = false, bool needsSmallerLimitInTempFolder = false)
    {
        if (!OperatingSystem.IsLinux())
            Skip = "This behavior exists only on Linux.";
        else if (!LinuxXattr.TempFolderHoldsAttributes)
            Skip = "The temp folder's file system holds no extended attributes or access control lists.";
        else if (needsSecondVolume && !SecondVolume.IsAvailable)
            Skip = "No second volume is reachable on this machine.";
        else if (needsSmallerLimitInTempFolder && !LinuxXattr.TempFolderHasTheSmallerLimit)
            Skip = "Needs a second volume that takes a large attribute the temp folder refuses.";
    }
}
