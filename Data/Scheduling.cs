using HospitalManagementSystem.Models;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HospitalManagementSystem.Data;

public sealed partial class HospitalRepository
{
    // Free-form rotating rosters remain bookable by staff. Published day ranges drive suggested slots.
    private (int Start, int End) Hours(DoctorRecord doctor, string date)
    {
        if (doctor.Status != "Active" || _db.ExecuteScalar<int>("""
            SELECT count(*) FROM operations WHERE kind='holidays' AND status='Active'
            AND json_extract(fields,'$.Doctor')=? AND json_extract(fields,'$.Date')=?
            """, doctor.DoctorId.ToString(), date) > 0) return (0, 0);
        var match = Regex.Match(doctor.ScheduleDays, @"^(Sun|Mon|Tue|Wed|Thu|Fri|Sat)-(Sun|Mon|Tue|Wed|Thu|Fri|Sat) (\d\d:\d\d)-(\d\d:\d\d)$");
        if (!match.Success) return (0, 1440);
        string[] days = CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames;
        int start = Array.IndexOf(days, match.Groups[1].Value), end = Array.IndexOf(days, match.Groups[2].Value);
        int day = (int)DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayOfWeek;
        if ((day - start + 7) % 7 > (end - start + 7) % 7) return (0, 0);
        int minutes(string time) => TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? (int)t.ToTimeSpan().TotalMinutes : 0;
        return (minutes(match.Groups[3].Value), minutes(match.Groups[4].Value));
    }

    private void CheckHours(DoctorRecord doctor, string date, string time)
    {
        var (start, end) = Hours(doctor, date);
        int minutes = (int)TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan().TotalMinutes;
        Require(minutes >= start && minutes < end, "Doctor unavailable. Check working hours and holidays.");
    }

    internal List<string> Availability(int doctorId, string date)
    {
        Require(DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _), "Choose a date.");
        var d = GetDoctor(doctorId) ?? throw new NotFoundException("Doctor unavailable.");
        var (start, end) = Hours(d, date);
        var busy = _db.Query("SELECT appointment_time FROM appointments WHERE doctor_id=? AND appointment_date=? AND status='Scheduled'", r => r.GetString(0), doctorId, date).ToHashSet();
        List<string> slots = [];
        for (int n = start; n < end; n += 30)
        {
            var time = $"{n / 60:D2}:{n % 60:D2}";
            if (!busy.Contains(time)) slots.Add(time);
        }
        return slots;
    }
}
