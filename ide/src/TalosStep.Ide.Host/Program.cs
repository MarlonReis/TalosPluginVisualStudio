using System;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.Ide.Host;

internal static class Program
{
    internal static Task<int> Main(string[] args) => new HostApplication(
        Console.OpenStandardInput(),
        Console.OpenStandardOutput(),
        Console.Error).RunAsync(args, CancellationToken.None);
}
