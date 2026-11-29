using System;
using System.Windows.Forms;

namespace Qwed.Tests
{
    static class RunnerChecks
    {
        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool pumped = false;
            using (var runner = new Runner(AppDomain.CurrentDomain.BaseDirectory))
            using (var timer = new Timer { Interval = 200 })
            {
                timer.Tick += delegate
                {
                    pumped = Application.MessageLoop;
                    timer.Stop();
                    runner.ExitThread();
                };
                timer.Start();
                Application.Run(runner);
            }
            if (!pumped || Application.OpenForms.Count != 0)
                throw new Exception("The tray runner did not start and dispose its windows correctly.");
            Console.WriteLine("Tray runner startup, message loop and shutdown checks passed.");
        }
    }
}
