using LibHac.Tools.FsSystem;
using Ryujinx.Ava.Systems.AppLibrary;
using Ryujinx.Ava.UI.Helpers;
using Ryujinx.Common.Logging;
using Ryujinx.HLE.HOS;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Ryujinx.Headless
{
    public partial class HeadlessRyujinx
    {
        /// <summary>
        /// Asks for the PIN of the parental controls when they restrict the game, as the game list does.
        /// </summary>
        /// <returns>True when the game may start</returns>
        private static bool ConfirmParentalControls(Options options)
        {
            ParentalControls.StartSession();

            if (!ParentalControls.Enabled || !IsRestricted(options))
            {
                return true;
            }

            if (options.ParentalControlsPin != null)
            {
                return TryUnlock(options.ParentalControlsPin);
            }

            // Started by another program: nobody can answer.
            if (Console.IsInputRedirected)
            {
                Logger.Error?.Print(LogClass.Application, "This game is restricted by parental controls. Start it with --parental-controls-pin.");

                return false;
            }

            while (true)
            {
                Console.Write("This game is restricted by parental controls. PIN (empty to cancel): ");

                string pin = ReadPin();

                if (pin.Length == 0)
                {
                    return false;
                }

                if (TryUnlock(pin))
                {
                    return true;
                }
            }
        }

        private static bool TryUnlock(string pin)
        {
            if (!ParentalControls.IsPin(pin))
            {
                Logger.Error?.Print(LogClass.Application, "The PIN of the parental controls is incorrect.");

                return false;
            }

            ParentalControls.Unlock();

            return true;
        }

        private static bool IsRestricted(Options options)
        {
            List<ApplicationData> applications = [];

            // A folder, or a file that can't be read, has no rating: restricted too.
            if (File.Exists(options.InputPath))
            {
                new ApplicationLibrary(_virtualFileSystem, IntegrityCheckLevel.None).TryGetApplicationsFromFile(options.InputPath, out applications);
            }

            if (applications.Count == 0)
            {
                applications = [new ApplicationData()];
            }

            return applications.Any(application => ParentalControlsPrompt.IsRestricted(application, options.SystemRegion, options.SystemLanguage));
        }

        private static string ReadPin()
        {
            string pin = string.Empty;

            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(intercept: true);

                if (key.Key == ConsoleKey.Enter)
                {
                    Console.WriteLine();

                    return pin;
                }

                if (key.Key == ConsoleKey.Backspace)
                {
                    if (pin.Length > 0)
                    {
                        pin = pin[..^1];
                        Console.Write("\b \b");
                    }
                }
                else if (char.IsAsciiDigit(key.KeyChar) && pin.Length < ParentalControls.MaxPinLength)
                {
                    pin += key.KeyChar;
                    Console.Write('*');
                }
            }
        }
    }
}
