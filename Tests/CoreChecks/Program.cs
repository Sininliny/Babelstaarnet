using System;
using System.IO;

internal static class Program
{
    public static int Main(string[] arguments)
    {
        if (arguments.Length > 0 && arguments[0] == "--simulate") return ReaderSimulation.Run();
        string temporary = Path.Combine(Path.GetTempPath(), "babelstaarnet-core-checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            int checks = 0;
            checks += ProfileSyncChecks.Run(temporary);
            checks += LearnerModelChecks.Run();
            checks += LearningLoopChecks.Run();
            checks += ProfileIntegrationChecks.Run(temporary);
            checks += SimulationChecks.Run();
            Console.WriteLine($"Passed {checks} portable core checks.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            try { Directory.Delete(temporary, recursive: true); } catch (IOException) { }
        }
    }
}
