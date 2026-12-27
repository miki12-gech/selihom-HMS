using HospitalManagementSystem.Models;

namespace HospitalManagementSystem.Data;

public sealed partial class HospitalRepository
{
    internal void Attach(UserSessionInfo u, int id, byte[] data)
    {
        if (Role(u.Role) != Admin) throw new UnauthorizedAccessException();
        Require(data.Length <= 2 * 1024 * 1024 && data.AsSpan().StartsWith("%PDF-"u8), "Select a PDF of at most 2 MiB.");
        _db.RunInTransaction(c =>
        {
            Require(c.ExecuteScalar<int>("SELECT COUNT(*) FROM operations WHERE id=? AND kind IN ('referrals','requestsMedical')", id) == 1, "Select a referral.");
            c.ExecuteNonQuery("INSERT INTO referral_files(referral,author,content) VALUES(?,?,?)", id, u.UserId, Convert.ToBase64String(data));
            Log(c, u, "File attached", id, new { fileId = c.LastInsertRowId() });
        });
    }

    internal List<int> Attachments(UserSessionInfo u, int id)
    {
        if (Role(u.Role) != Admin) throw new UnauthorizedAccessException();
        return _db.Query("SELECT id FROM referral_files WHERE referral=? ORDER BY id", r => r.GetInt32(0), id);
    }

    internal byte[] Download(UserSessionInfo u, int id)
    {
        if (Role(u.Role) != Admin) throw new UnauthorizedAccessException();
        var data = _db.ExecuteScalar<string>("SELECT content FROM referral_files WHERE id=?", id) ?? throw new NotFoundException("File unavailable.");
        Audit(u, "Download file", id.ToString());
        return Convert.FromBase64String(data);
    }
}
