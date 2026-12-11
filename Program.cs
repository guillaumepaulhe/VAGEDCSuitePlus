using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace VAGSuite
{
    static class Program
    {
        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            // Held while the app runs: the installer (installer\VAGEDCSuitePlus.iss, AppMutexName)
            // waits for it to be released before it replaces the files during an update.
            System.Threading.Mutex appMutex = new System.Threading.Mutex(false, "VAGEDCSuitePlus.AppMutex");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            DevExpress.UserSkins.OfficeSkins.Register();
            DevExpress.UserSkins.BonusSkins.Register();
            Application.Run(new frmMain());
            GC.KeepAlive(appMutex);
        }
    }
}
