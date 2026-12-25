using System;
using System.Globalization;

namespace Scrinium.Core.Config
{
    /// <summary>
    /// When the daily update of every index is due (Configuración › Índices; Windows, Mac and Linux). A day it could not run at its hour (the computer asleep, the
    /// app closed) it runs as soon as it can that same day; never twice a day.
    /// </summary>
    public static class DailySchedule
    {
        public const string DefaultTime = "03:00";

        /// <param name="last">The day it last ran, as <see cref="Today"/> wrote it.</param>
        public static bool Due(bool enabled, string time, string last, DateTime now)
        {
            if (!enabled || !TryParseTime(time, out var at)) return false;
            return now.TimeOfDay >= at && last != Today(now);
        }

        public static string Today(DateTime now) => now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>«3:00», «03:00» or «3» as a time of day.</summary>
        public static bool TryParseTime(string text, out TimeSpan at)
        {
            at = TimeSpan.Zero;
            var value = (text ?? "").Trim();
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var hour)) { if (hour < 0 || hour > 23) return false; at = TimeSpan.FromHours(hour); return true; }
            return TimeSpan.TryParseExact(value, new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out at) && at < TimeSpan.FromDays(1);
        }

        /// <summary>The time as it is kept: «03:00».</summary>
        public static string Format(TimeSpan at) => at.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }
}
