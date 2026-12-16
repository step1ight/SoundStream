using System;
using System.IO;
using System.Globalization;

namespace SoundStream
{
    // Keep the language independent of audio preferences, so the setup wizard
    // can change it while the installed application has its own settings open.
    internal static class Ui
    {
        static volatile bool english;
        internal static bool English { get { return english; } set { english=value; } }
        internal static string T(string ru, string en) { return english ? en : ru; }
#if QA
        static readonly string Folder = Preferences.Folder;
#else
        static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SoundStream");
#endif
        static readonly string FileName = Path.Combine(Folder,"language.txt");
        internal static void Load()
        {
            English = !String.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,"ru",StringComparison.OrdinalIgnoreCase);
            try {
                string choice=File.ReadAllText(FileName).Trim();
                if(choice=="ru" || choice=="en") English=choice=="en";
            } catch(IOException) { } catch(UnauthorizedAccessException) { }
        }
        internal static bool Save()
        {
            try {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FileName,English?"en":"ru");
                return true;
            } catch(IOException) { return false; } catch(UnauthorizedAccessException) { return false; }
        }
    }
}
