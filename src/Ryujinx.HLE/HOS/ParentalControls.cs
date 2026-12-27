using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using Ryujinx.HLE.HOS.SystemState;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Ryujinx.HLE.HOS
{
    /// <summary>nn::pctl::SafetyLevel, as the HOME Menu names them.</summary>
    public enum ParentalControlLevel
    {
        None,
        Custom,
        YoungChild,
        Child,
        Teen,
    }

    /// <summary>nn::pctl::RestrictionSettings. A rating age of 0 means no limit.</summary>
    public readonly record struct ParentalControlSettings(byte RatingAge, bool SnsPost, bool FreeCommunication);

    /// <summary>
    /// The parental controls of the console: the PIN, the restriction level and what they forbid. The rules
    /// (presets, rating organizations, age check) are those of the pctl module of firmware 22.5.0.
    /// They are on as soon as a PIN is set, and are kept in the data folder of the emulator.
    /// </summary>
    public static class ParentalControls
    {
        public const int MinPinLength = 4;
        public const int MaxPinLength = 8;

        private const string FileName = "openpak_parental_controls.txt";

        // The positions of nn::ns::RatingOrganization in the ages of a game.
        private const int Usk = 5;
        private const int Iarc = 12;

        private const int MaxCommunicationApplications = 3000;

        private static readonly object _lock = new();

        private static bool _loaded;
        private static string _pin = string.Empty;
        private static ParentalControlLevel _level;
        private static ParentalControlSettings _current;
        private static ParentalControlSettings _custom;
        private static byte? _organization;
        private static bool _stereoVision;
        private static readonly Dictionary<ulong, bool> _communicationApplications = [];

        private static bool _unlocked;
        private static int _settingsEntered;

        /// <summary>The PIN was set, changed or removed.</summary>
        public static event Action PinChanged;

        public static bool Enabled => Read(() => _pin.Length != 0);

        public static string Pin => Read(() => _pin);

        public static ParentalControlLevel Level => Read(() => _level);

        /// <summary>What is restricted now.</summary>
        public static ParentalControlSettings Current => Read(() => _current);

        /// <summary>The PIN was entered: nothing is restricted until <see cref="Relock"/>.</summary>
        public static bool TemporarilyUnlocked => Read(() => _unlocked);

        public static bool RestrictedSettingsEntered => Read(() => _settingsEntered > 0);

        /// <summary>Forgets what only lasts while the console is on. Call this before a game or the HOME Menu starts.</summary>
        public static void StartSession()
        {
            lock (_lock)
            {
                _unlocked = false;
                _settingsEntered = 0;
            }
        }

        public static void Unlock()
        {
            lock (_lock)
            {
                _unlocked = true;
            }
        }

        public static void Relock()
        {
            lock (_lock)
            {
                _unlocked = false;
            }
        }

        public static void EnterRestrictedSettings()
        {
            lock (_lock)
            {
                _settingsEntered++;
            }
        }

        public static void LeaveRestrictedSettings()
        {
            lock (_lock)
            {
                _settingsEntered = Math.Max(0, _settingsEntered - 1);
            }
        }

        public static void ResetRestrictedSettingsEntered()
        {
            lock (_lock)
            {
                _settingsEntered = 0;
            }
        }

        public static bool IsValidPin(string pin)
            => pin != null && pin.Length is >= MinPinLength and <= MaxPinLength && pin.All(char.IsAsciiDigit);

        public static bool IsPin(string pin) => Read(() => _pin.Length != 0 && _pin == pin);

        /// <summary>Sets the PIN, or turns parental controls off with an empty one.</summary>
        /// <returns>False when it is not made of 4 to 8 digits</returns>
        public static bool SetPin(string pin)
        {
            if (!string.IsNullOrEmpty(pin) && !IsValidPin(pin))
            {
                return false;
            }

            Change(() => _pin = pin ?? string.Empty);
            PinChanged?.Invoke();

            return true;
        }

        public static void SetLevel(ParentalControlLevel level, RegionCode region, SystemLanguage language)
        {
            Change(() =>
            {
                _organization ??= DefaultOrganization(region, language);
                _level = level;
                _current = level == ParentalControlLevel.Custom ? _custom : Preset(level, region);
            });
        }

        /// <summary>What a level restricts.</summary>
        public static ParentalControlSettings SettingsOf(ParentalControlLevel level, RegionCode region)
            => level == ParentalControlLevel.Custom ? Read(() => _custom) : Preset(level, region);

        public static void SetCustomSettings(ParentalControlSettings settings, RegionCode region, SystemLanguage language)
        {
            Change(() =>
            {
                _custom = settings;

                if (_level == ParentalControlLevel.Custom)
                {
                    _organization ??= DefaultOrganization(region, language);
                    _current = settings;
                }
            });
        }

        public static byte Organization(RegionCode region, SystemLanguage language)
            => Read(() => _organization) ?? DefaultOrganization(region, language);

        public static void SetOrganization(byte organization) => Change(() => _organization = organization);

        /// <summary>Removes the PIN and every setting.</summary>
        public static void Delete()
        {
            Change(() =>
            {
                Clear();
                _unlocked = false;
                _settingsEntered = 0;
            });

            PinChanged?.Invoke();
        }

        /// <summary>What is restricted, as nn::pctl::Feature flags.</summary>
        public static uint RestrictedFeatures => Read(() => _pin.Length == 0
            ? 0u
            : (_current.RatingAge != 0 ? 1u : 0u) | (_current.SnsPost ? 2u : 0u) | (_current.FreeCommunication ? 4u : 0u));

        /// <summary>Tells whether the rating of a game is above the age allowed.</summary>
        /// <param name="ratings">The age for each organization, negative where the game has no rating</param>
        public static bool IsRatingRestricted(ReadOnlySpan<sbyte> ratings, RegionCode region, SystemLanguage language)
        {
            byte limit;

            lock (_lock)
            {
                Load();

                if (_pin.Length == 0 || _unlocked || _current.RatingAge == 0)
                {
                    return false;
                }

                limit = _current.RatingAge;
            }

            return !IsAgeAllowed(limit, Organization(region, language), ratings);
        }

        public static bool IsSnsPostRestricted => Read(() => _pin.Length != 0 && !_unlocked && _current.SnsPost);

        /// <summary>The restriction of the VR mode, which is set apart from the level.</summary>
        public static bool StereoVision
        {
            get => Read(() => _pin.Length != 0 && _stereoVision);
            set => Change(() => _stereoVision = value);
        }

        public static bool IsStereoVisionRestricted => Read(() => _pin.Length != 0 && !_unlocked && _stereoVision);

        /// <summary>Tells whether a game may not let its players talk or exchange content with others.</summary>
        public static bool IsFreeCommunicationRestricted(ulong applicationId) => Read(() =>
        {
            if (_pin.Length == 0 || _unlocked || !_current.FreeCommunication)
            {
                return false;
            }

            // The games allowed one by one only count for the custom level.
            return _level != ParentalControlLevel.Custom ||
                   !_communicationApplications.TryGetValue(applicationId, out bool restricted) || restricted;
        });

        public static KeyValuePair<ulong, bool>[] CommunicationApplications => Read(() => _communicationApplications.ToArray());

        public static void AddCommunicationApplication(ulong applicationId, bool restricted)
        {
            if (Read(() => _communicationApplications.ContainsKey(applicationId) || _communicationApplications.Count >= MaxCommunicationApplications))
            {
                return;
            }

            Change(() => _communicationApplications.TryAdd(applicationId, restricted));
        }

        public static void UpdateCommunicationApplications(IEnumerable<KeyValuePair<ulong, bool>> applications)
        {
            Change(() =>
            {
                foreach ((ulong id, bool restricted) in applications)
                {
                    if (_communicationApplications.ContainsKey(id))
                    {
                        _communicationApplications[id] = restricted;
                    }
                }
            });
        }

        public static void ClearCommunicationApplications() => Change(_communicationApplications.Clear);

        internal static bool IsAgeAllowed(byte limit, byte organization, ReadOnlySpan<sbyte> ratings)
        {
            if (organization < ratings.Length && ratings[organization] >= 0)
            {
                return ratings[organization] <= limit;
            }

            // Germany: a game its organization did not rate is not allowed.
            if (organization == Usk)
            {
                return false;
            }

            if (ratings.Length > Iarc && ratings[Iarc] >= 0)
            {
                return ratings[Iarc] <= limit;
            }

            // The highest age of the other organizations. Without any, the game is not allowed.
            int highest = -1;

            foreach (sbyte rating in ratings)
            {
                highest = Math.Max(highest, rating);
            }

            return highest >= 0 && highest <= limit;
        }

        internal static ParentalControlSettings Preset(ParentalControlLevel level, RegionCode region)
        {
            // China has no age ratings. Teenagers may not communicate freely in Japan, Korea and Taiwan.
            bool rated = region != RegionCode.China;
            bool teenCommunication = region is RegionCode.Japan or RegionCode.Korea or RegionCode.Taiwan;

            return level switch
            {
                ParentalControlLevel.YoungChild => new ParentalControlSettings((byte)(rated ? 7 : 0), true, true),
                ParentalControlLevel.Child => new ParentalControlSettings((byte)(rated ? 12 : 0), true, true),
                ParentalControlLevel.Teen => new ParentalControlSettings((byte)(rated ? 16 : 0), false, teenCommunication),
                _ => default,
            };
        }

        internal static byte DefaultOrganization(RegionCode region, SystemLanguage language)
        {
            const byte Cero = 0, GracGcrb = 1, Gsrmr = 2, Esrb = 3, ClassInd = 4, Pegi = 6, PegiBbfc = 8, Russian = 9, Acb = 10;

            return region switch
            {
                RegionCode.USA => language is SystemLanguage.Portuguese or SystemLanguage.BrazilianPortuguese ? ClassInd : Esrb,
                RegionCode.Europe => language switch
                {
                    SystemLanguage.AmericanEnglish or SystemLanguage.BritishEnglish => PegiBbfc,
                    SystemLanguage.German => Usk,
                    SystemLanguage.Russian => Russian,
                    _ => Pegi,
                },
                RegionCode.Australia => Acb,
                RegionCode.Korea or RegionCode.Taiwan =>
                    language is SystemLanguage.Taiwanese or SystemLanguage.TraditionalChinese ? Gsrmr : GracGcrb,
                _ => Cero,
            };
        }

        private static T Read<T>(Func<T> read)
        {
            lock (_lock)
            {
                Load();

                return read();
            }
        }

        private static void Change(Action change)
        {
            lock (_lock)
            {
                Load();
                change();
                Save();
            }
        }

        private static void Clear()
        {
            _pin = string.Empty;
            _level = ParentalControlLevel.None;
            _current = default;
            _custom = default;
            _organization = null;
            _stereoVision = false;
            _communicationApplications.Clear();
        }

        /// <summary>Reads the file again at the next use.</summary>
        internal static void Reload()
        {
            lock (_lock)
            {
                Clear();
                _unlocked = false;
                _settingsEntered = 0;
                _loaded = false;
            }
        }

        private static string FilePath => Path.Combine(AppDataManager.BaseDirPath, FileName);

        private static void Load()
        {
            if (_loaded)
            {
                return;
            }

            _loaded = true;

            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int equals = line.IndexOf('=');

                        if (equals > 0)
                        {
                            Parse(line[..equals].Trim(), line[(equals + 1)..].Trim());
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Logger.Warning?.Print(LogClass.ServicePctl, $"Parental controls not read: {e.Message}");
            }
        }

        private static void Parse(string key, string value)
        {
            switch (key)
            {
                case "pin" when IsValidPin(value):
                    _pin = value;
                    break;
                case "level" when int.TryParse(value, CultureInfo.InvariantCulture, out int level) && level is >= 0 and <= (int)ParentalControlLevel.Teen:
                    _level = (ParentalControlLevel)level;
                    break;
                case "current" when TryParseSettings(value, out ParentalControlSettings settings):
                    _current = settings;
                    break;
                case "custom" when TryParseSettings(value, out ParentalControlSettings settings):
                    _custom = settings;
                    break;
                case "organization" when byte.TryParse(value, CultureInfo.InvariantCulture, out byte organization):
                    _organization = organization;
                    break;
                case "vr":
                    _stereoVision = value == "1";
                    break;
                case "communication":
                    string[] parts = value.Split(',');

                    if (parts.Length == 2 && ulong.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong id))
                    {
                        _communicationApplications[id] = parts[1] == "1";
                    }

                    break;
            }
        }

        private static bool TryParseSettings(string value, out ParentalControlSettings settings)
        {
            string[] parts = value.Split(',');

            settings = default;

            if (parts.Length != 3 || !byte.TryParse(parts[0], CultureInfo.InvariantCulture, out byte age))
            {
                return false;
            }

            settings = new ParentalControlSettings(age, parts[1] == "1", parts[2] == "1");

            return true;
        }

        private static void Save()
        {
            static string Text(ParentalControlSettings settings)
                => string.Create(CultureInfo.InvariantCulture, $"{settings.RatingAge},{(settings.SnsPost ? 1 : 0)},{(settings.FreeCommunication ? 1 : 0)}");

            List<string> lines =
            [
                $"pin={_pin}",
                $"level={(int)_level}",
                $"current={Text(_current)}",
                $"custom={Text(_custom)}",
                $"vr={(_stereoVision ? 1 : 0)}",
            ];

            if (_organization is { } organization)
            {
                lines.Add($"organization={organization}");
            }

            lines.AddRange(_communicationApplications.Select(application => $"communication={application.Key:x16},{(application.Value ? 1 : 0)}"));

            try
            {
                // Written aside first: a write cut short would turn the restrictions off.
                string temporaryPath = FilePath + ".tmp";

                File.WriteAllLines(temporaryPath, lines);
                File.Move(temporaryPath, FilePath, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Logger.Error?.Print(LogClass.ServicePctl, $"Parental controls not saved: {e.Message}");
            }
        }
    }
}
