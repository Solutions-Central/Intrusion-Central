using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Tools
{
    internal enum PasscodeSource
    {
        Prompt,
        Environment,
        Saved,
    }

    /// <summary>
    /// Gets the automation passcode for the developer tools without ever showing it or taking it from
    /// the command line, where it would be visible to other programs and saved in shell history.
    ///
    /// Order: the XPINTRUSION_PASSCODE environment variable, then a copy saved with --save-passcode,
    /// then a prompt. A saved copy is encrypted by Windows for the signed-in user only (DPAPI): it is
    /// not readable by other accounts, but any program running as that user can use it.
    ///
    /// An entry of the wrong length is refused here, before anything is sent to the panel.
    /// </summary>
    internal static class PasscodePrompt
    {
        public const string EnvironmentVariable = "XPINTRUSION_PASSCODE";

        private const string LengthRule = "The automation passcode is 6 to 24 characters.";

        private static string SavedFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XpIntrusion", "dev-passcode.bin");

        public static bool HasSaved => File.Exists(SavedFile);

        /// <summary>Where the passcode returned by the last <see cref="Read"/> came from.</summary>
        public static PasscodeSource LastSource { get; private set; } = PasscodeSource.Prompt;

        public static string Read()
        {
            string? fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
            if (!string.IsNullOrEmpty(fromEnvironment))
            {
                if (!Mode2Client.IsValidPasscode(fromEnvironment))
                {
                    throw new InvalidOperationException(LengthRule + " The one in " + EnvironmentVariable + " is not, so nothing was sent to the panel.");
                }

                LastSource = PasscodeSource.Environment;
                return fromEnvironment!;
            }

            string? saved = ReadSaved();
            if (saved != null)
            {
                LastSource = PasscodeSource.Saved;
                return saved;
            }

            LastSource = PasscodeSource.Prompt;
            return Ask();
        }

        /// <summary>Asks at the console. The entry is shown as stars, and asked again if its length cannot be right.</summary>
        public static string Ask()
        {
            if (Console.IsInputRedirected)
            {
                throw new InvalidOperationException("No passcode was supplied. Run this in a console window, or set " + EnvironmentVariable + ".");
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                Console.Write("Automation passcode (hidden): ");
                string text = ReadHidden();
                if (Mode2Client.IsValidPasscode(text)) return text;

                Console.WriteLine("That entry was " + text.Length + " characters. " + LengthRule);
                Console.WriteLine("It is the Automation Passcode from the panel's automation settings, not a keypad user passcode.");
                Console.WriteLine("Nothing was sent to the panel.");
            }

            throw new InvalidOperationException("No usable passcode was entered.");
        }

        /// <summary>Keeps an encrypted copy for later runs. Call this only after the panel has accepted the passcode.</summary>
        public static void Store(string passcode)
        {
            byte[] plain = Encoding.UTF8.GetBytes(passcode);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SavedFile)!);
                File.WriteAllBytes(SavedFile, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }
        }

        public static string SavedLocation => SavedFile;

        /// <summary>Deletes the saved copy. Returns whether there was one.</summary>
        public static bool Forget()
        {
            if (!HasSaved) return false;
            File.Delete(SavedFile);
            return true;
        }

        private static string? ReadSaved()
        {
            if (!HasSaved) return null;

            byte[] plain;
            try
            {
                plain = ProtectedData.Unprotect(File.ReadAllBytes(SavedFile), null, DataProtectionScope.CurrentUser);
            }
            catch (CryptographicException)
            {
                Console.WriteLine("The saved passcode could not be read, so it is being ignored. Save it again with --save-passcode.");
                return null;
            }

            try
            {
                string text = Encoding.UTF8.GetString(plain);
                if (Mode2Client.IsValidPasscode(text)) return text;

                Console.WriteLine("The saved passcode is not 6 to 24 characters, so it is being ignored. Save it again with --save-passcode.");
                return null;
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }
        }

        private static string ReadHidden()
        {
            var text = new StringBuilder();
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Enter) break;
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (text.Length > 0)
                    {
                        text.Length--;
                        Console.Write("\b \b");
                    }
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    text.Append(key.KeyChar);
                    Console.Write('*');
                }
            }

            Console.WriteLine();
            return text.ToString();
        }
    }
}
