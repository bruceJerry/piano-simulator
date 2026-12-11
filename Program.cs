using System;
using System.Windows.Forms;

namespace PianoApp
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
#if NET48
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
#else
            ApplicationConfiguration.Initialize();
#endif
            Application.Run(new MainForm());
        }
    }
}
