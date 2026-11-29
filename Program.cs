using System;
using System.Windows.Forms;

namespace AudioMatcher
{
    internal static class Program
    {
        // WinForms requires this so UI components can safely on main thread
        [STAThread]
        static void Main()
        {
            // Init default WinForms config and launch MainForm (the app window)
            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());
        }
    }
}