using Ryujinx.Online;
using System;

namespace Ryujinx.Common.Configuration
{
    /// <summary>Country code of the OpenPak account (BAAS user profile).</summary>
    public static class OnlineCountry
    {
        public static bool Enabled => true;

        public static string Get()
        {
            return Normalize(OnlineSession.Country(OnlineAccount.ProfileUserId));
        }

        public static void Prepare()
        {
        }

        public static string Normalize(string value)
        {
            if (value == null)
            {
                return "";
            }

            value = value.Trim();
            if (value.Length != 2)
            {
                return "";
            }

            char a = char.ToUpperInvariant(value[0]);
            char b = char.ToUpperInvariant(value[1]);
            return a is >= 'A' and <= 'Z' && b is >= 'A' and <= 'Z' ? new string(new[] { a, b }) : "";
        }
    }
}
