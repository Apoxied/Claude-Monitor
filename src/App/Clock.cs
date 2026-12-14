using System;
using System.Globalization;
using System.Linq;

namespace ClaudeMonitor
{
    /// <summary>
    /// The one place a date or time is turned into text. Every stamp on screen and in the log comes from here, so
    /// each one follows the person's choices (date order, 12 or 24 hours, time zone) and each one names its zone.
    /// With nothing chosen, Windows' own region settings decide.
    /// </summary>
    static class Clock
    {
        public static readonly string[] DateFormats = { "system", "MM/dd/yyyy", "dd/MM/yyyy", "yyyy-MM-dd" };

        static TimeZoneInfo Zone
        {
            get
            {
                string id = Config.Text("timeZone");
                if (id == "system") return TimeZoneInfo.Local;
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch (Exception e) when (e is TimeZoneNotFoundException || e is InvalidTimeZoneException) { return TimeZoneInfo.Local; }
            }
        }

        static bool TwelveHour
        {
            get
            {
                string choice = Config.Text("clock");
                // Windows writes 24-hour time with a capital H in its pattern.
                return choice == "12" || (choice == "system" && !CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains("H"));
            }
        }

        static string DatePattern
        {
            get
            {
                string choice = Config.Text("dateFormat");
                if (choice != "system") return choice;
                // The region's own order of day, month and year, always written with two-digit day and month and a full year.
                string pattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
                char separator = pattern.FirstOrDefault(c => !char.IsLetter(c));
                var parts = pattern.Split(new[] { separator }, StringSplitOptions.RemoveEmptyEntries).Select(p => p[0] == 'd' ? "dd" : p[0] == 'M' ? "MM" : "yyyy");
                return string.Join(separator == '\0' ? "/" : separator.ToString(), parts);
            }
        }

        /// <summary>A time on this PC's clock, moved to the chosen zone.</summary>
        static DateTime In(DateTime local) { return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(local, DateTimeKind.Local), Zone); }

        /// <summary>
        /// The short name of the zone at a moment: CST or CDT for Central time. Windows only knows the long names, so
        /// the initials are used when the name has the usual shape, and the UTC offset otherwise.
        /// </summary>
        static string ZoneName(DateTime inZone)
        {
            TimeZoneInfo zone = Zone;
            bool summer = zone.IsDaylightSavingTime(inZone);
            string name = summer ? zone.DaylightName : zone.StandardName;
            string[] words = name.Split(' ');
            if (zone.Id == "UTC") return "UTC";
            if (words.Length >= 3 && words[words.Length - 1] == "Time" && words.All(w => char.IsLetter(w[0])))
                return new string(words.Select(w => char.ToUpperInvariant(w[0])).ToArray());
            TimeSpan offset = zone.GetUtcOffset(inZone);
            return "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString(offset.Minutes == 0 ? "%h" : @"h\:mm");
        }

        static string TimeOf(DateTime inZone, bool seconds)
        {
            string pattern = TwelveHour ? (seconds ? "hh:mm:ss tt" : "h:mm tt") : (seconds ? "HH:mm:ss" : "HH:mm");
            return inZone.ToString(pattern, CultureInfo.InvariantCulture) + " " + ZoneName(inZone);
        }

        /// <summary>The full stamp, as used in the log and wherever a moment is recorded: 12/31/2026 (03:41:36 PM CST).</summary>
        public static string Stamp(DateTime local)
        {
            DateTime t = In(local);
            return t.ToString(DatePattern, CultureInfo.InvariantCulture) + " (" + TimeOf(t, true) + ")";
        }

        /// <summary>A shorter stamp for tight places: Thu 12/31 (3:41 PM CST).</summary>
        public static string Short(DateTime local)
        {
            DateTime t = In(local);
            string date = DatePattern.Replace("yyyy", "").Trim('/', '-', '.');
            return t.ToString("ddd ", CultureInfo.InvariantCulture) + t.ToString(date, CultureInfo.InvariantCulture) + " (" + TimeOf(t, false) + ")";
        }

        /// <summary>A calendar day with no time of day, as for an expiry: 03/09/2027 (CST).</summary>
        public static string Date(DateTime local)
        {
            DateTime t = In(local);
            return t.ToString(DatePattern, CultureInfo.InvariantCulture) + " (" + ZoneName(t) + ")";
        }

        /// <summary>A time of day on its own, for moments that are clearly today: 3:41:36 PM CST.</summary>
        public static string Time(DateTime local, bool seconds = true) { return TimeOf(In(local), seconds); }

        /// <summary>A day with no time, for chart labels: Thu 31.</summary>
        public static string Day(DateTime local) { return In(local).ToString("ddd d", CultureInfo.InvariantCulture); }

        /// <summary>The name of the zone in use, for headings above columns of days.</summary>
        public static string ZoneNow { get { return ZoneName(In(DateTime.Now)); } }
    }
}
