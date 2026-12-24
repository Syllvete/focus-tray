using System;
using System.Diagnostics;
using System.Threading;

namespace FocusTrayTests
{
    public static class TestWorker
    {
        public static int Main(string[] args)
        {
            Process child = null;
            if (args.Length > 0 && args[0] == "--spawn-child")
            {
                Thread.Sleep(250);
                child = Process.Start(new ProcessStartInfo
                {
                    FileName = Process.GetCurrentProcess().MainModule.FileName,
                    Arguments = "--sleep",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                Console.WriteLine("CHILD_PID=" + child.Id);
                Console.Out.Flush();
            }

            Thread.Sleep(30000);
            try { if (child != null && !child.HasExited) child.Kill(); } catch { }
            return 0;
        }
    }
}
