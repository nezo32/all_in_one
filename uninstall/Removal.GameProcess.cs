using System.Diagnostics;

namespace AllInOne.Uninstall
{
    internal static class GameProcess
    {
        internal static bool IsRunning()
        {
            Process[] matches = Process.GetProcessesByName("Supermarket Simulator");
            foreach (Process process in matches) process.Dispose();
            return matches.Length != 0;
        }
    }
}
