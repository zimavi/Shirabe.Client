namespace Shirabe.Tests;

/// <summary>What a plugin in the macOS sandbox cannot do. CI runs these without skips on macOS.</summary>
public sealed class MacSandboxTests : UnixSandboxTests
{
    protected override bool Here => OperatingSystem.IsMacOS();

    protected override string Needs => "macOS";
}