using System;

namespace TalosStep.Ide.Engine.Tests;

internal static class TestPipe
{
    public static string NewName() => "tt." + Guid.NewGuid().ToString("N");
}
