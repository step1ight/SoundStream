using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace SoundStream
{
    // Exercise local validation and cleanup only. Never download or launch a package.
    internal static class UpdatePackageTests
    {
        const string Installer = "SoundStream-Setup.exe";

        static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException(description);
            Console.WriteLine("OK  " + description);
        }

        static void Reject<T>(Action test, string description) where T : Exception
        {
            try { test(); }
            catch (T) { Console.WriteLine("OK  " + description); return; }
            throw new InvalidOperationException(description);
        }

        static UpdateRelease Describe(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
            {
                string hex = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                var version = Version.Parse(FileVersionInfo.GetVersionInfo(path).FileVersion);
                return new UpdateRelease(version, hex, stream.Length);
            }
        }

        static void Verify(string path, UpdateRelease release)
        {
            using (UpdatePackage.VerifiedImage(path, release)) { }
        }

        static bool Writable(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    return true;
            }
            catch (IOException ex)
            {
                if (ex.HResult != unchecked((int)0x80070020)) throw; // ERROR_SHARING_VIOLATION
                return false;
            }
        }

        static void TestCleanup(string setup, UpdateRelease release)
        {
            string root = Path.Combine(Preferences.Folder, "Updates");
            Directory.CreateDirectory(Preferences.Folder);
            if ((File.GetAttributes(Preferences.Folder) & FileAttributes.ReparsePoint) != 0 ||
                Directory.Exists(root) && ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
                Directory.GetFileSystemEntries(root).Length != 0))
                throw new IOException("Expected an isolated QA update folder");

            string single = Path.Combine(root, Guid.NewGuid().ToString("N"));
            string mixed = Path.Combine(root, Guid.NewGuid().ToString("N"));
            string nested = Path.Combine(mixed, "keep");
            string other = Path.Combine(root, "other");
            string image = Path.Combine(single, Installer);
            string partial = Path.Combine(mixed, Installer);
            string[] keep = { Path.Combine(mixed, "keep.txt"), Path.Combine(nested, Installer),
                              Path.Combine(other, Installer), Path.Combine(root, Installer) };
            try
            {
                Directory.CreateDirectory(single);
                Directory.CreateDirectory(nested);
                Directory.CreateDirectory(other);
                File.WriteAllText(partial, "partial");
                foreach (string path in keep) File.WriteAllText(path, "untouched");

                // Package.Run may have loaded the original EXE. Use an independent
                // copy so only VerifiedImage can account for the sharing violation.
                File.Copy(setup, image);
                Check(Writable(image), "The QA setup copy starts unlocked");
                using (var held = UpdatePackage.VerifiedImage(image, release))
                {
                    Check(held.CanRead && !held.CanWrite && !Writable(image), "Verification holds the setup image against writes");
                    UpdatePackage.CleanOldDownloads();
                    Check(File.Exists(image), "Cleanup cannot delete the held setup image");
                }
                Check(Writable(image), "Disposing the verification handle releases the image");
                UpdatePackage.CleanOldDownloads();
                Check(!Directory.Exists(single) && !File.Exists(partial), "Cleanup removes only staged installer files and empty staging folders");
                foreach (string path in keep)
                    if (File.ReadAllText(path) != "untouched") throw new IOException("Unrelated QA file changed");
                Console.WriteLine("OK  Unrelated files, folders and nested installers survive update cleanup");
            }
            finally
            {
                foreach (string path in keep) if (File.Exists(path)) File.Delete(path);
                if (File.Exists(partial)) File.Delete(partial);
                if (File.Exists(image)) File.Delete(image);
                foreach (string dir in new[] { nested, mixed, single, other, root })
                    if (Directory.Exists(dir)) Directory.Delete(dir, false);
            }
        }

        internal static void Run()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string setup = Path.Combine(dir, Installer);
            string app = Path.Combine(dir, "SoundStream.exe");
            var actual = Describe(setup);
            Version current = UpdatePackage.Current;
            var next = new Version(current.Major + 1, 0, 0, 0);
            string sha = actual.Sha256;
            string changed = (sha[0] == '0' ? "1" : "0") + sha.Substring(1);
            Verify(setup, actual);
            Check(actual.Version == current, "The official setup image passes verification and matches the current version");
            Reject<InvalidDataException>(() => Verify(setup, new UpdateRelease(current, sha, actual.Size + 1)), "Reject incorrect installer size");
            Reject<InvalidDataException>(() => Verify(setup, new UpdateRelease(current, changed, actual.Size)), "Reject incorrect SHA-256");
            Reject<InvalidDataException>(() => Verify(setup, new UpdateRelease(next, sha, actual.Size)), "Reject a different release version with the right hash");
            var wrongProduct = Describe(app);
            Reject<InvalidDataException>(() => Verify(app, wrongProduct), "Reject the app executable even with its own version, size and SHA-256");
            Reject<InvalidOperationException>(() => { using (new UpdatePackage(actual)) { } }, "Reject reinstallation of the current version");
            var old = new UpdateRelease(new Version(0, 0, 0, 0), sha, actual.Size);
            Reject<InvalidOperationException>(() => { using (new UpdatePackage(old)) { } }, "Reject a downgrade");
            using (new UpdatePackage(new UpdateRelease(next, sha, actual.Size))) { }
            TestCleanup(setup, actual);
        }
    }
}
