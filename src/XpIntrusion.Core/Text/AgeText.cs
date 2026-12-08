using System;
using System.Globalization;

namespace XpIntrusion.Core.Text
{
    /// <summary>Formats how long ago something happened, the way the screens show it.</summary>
    public static class AgeText
    {
        /// <summary>"01:13 Ago" under ten minutes, "22 min Ago" under an hour, "4 h 17 min Ago" after that.</summary>
        public static string Format(TimeSpan age)
        {
            if (age < TimeSpan.Zero) age = TimeSpan.Zero;

            if (age < TimeSpan.FromMinutes(10))
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00} Ago", (int)age.TotalMinutes, age.Seconds);
            }

            if (age < TimeSpan.FromHours(1))
            {
                return string.Format(CultureInfo.InvariantCulture, "{0} min Ago", (int)age.TotalMinutes);
            }

            if (age < TimeSpan.FromDays(1))
            {
                return string.Format(CultureInfo.InvariantCulture, "{0} h {1} min Ago", (int)age.TotalHours, age.Minutes);
            }

            int days = (int)age.TotalDays;
            return string.Format(CultureInfo.InvariantCulture, days == 1 ? "{0} Day Ago" : "{0} Days Ago", days);
        }
    }
}
