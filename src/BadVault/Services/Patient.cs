namespace BadVault.Services;

/// <summary>
/// Opening files that are busy for a moment. The first time a file is opened, Windows can refuse a second opening for
/// some 20 ms ("access denied", even for reading; probably the virus scanner having its look). The player opens a song
/// for its sound and its artwork at the same time, so now and then one of the two would fail for no visible reason.
/// </summary>
public static class Patient
{
    private const int AccessDenied = unchecked((int)0x80070005), SharingViolation = unchecked((int)0x80070020);
    private const int WaitMs = 25, Tries = 12;

    /// <summary>Open something, trying again for about a third of a second if the file is busy. Not for the UI thread.</summary>
    public static T Open<T>(Func<T> open)
    {
        for (int i = 1; ; i++)
        {
            try { return open(); }
            catch (Exception ex) when (i < Tries && ex.HResult is (AccessDenied or SharingViolation)) { }
            Thread.Sleep(WaitMs);
        }
    }
}
