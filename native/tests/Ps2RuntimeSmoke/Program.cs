using RetroHub.Sync;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("This checks the embedded Windows PS2 runtime.");
using var session = EmulatorSession.Create(EmulatorEngine.Pcsx2);
if (!string.IsNullOrEmpty(session.LastError))
    throw new InvalidOperationException(session.LastError);
var fingerprint = session.StateCoreBuild;
if (!Identifiers.IsSha256(fingerprint))
    throw new InvalidOperationException("The PS2 state API fingerprint is missing.");
Console.WriteLine("The .NET session loads the dedicated PS2 runtime and binds its state API: " + fingerprint);
