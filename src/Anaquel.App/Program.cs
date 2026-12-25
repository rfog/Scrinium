using System;
using Scrinium.Core;
using Scrinium.Drawing;

namespace Anaquel
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Before anything of WPF: this one has no windows, no log and no data folder
            if (args.Length == 1 && args[0] == DrawingProcess.Argument) { WindowsPdf.Serve(); return; }
            App.Main();
        }
    }
}
