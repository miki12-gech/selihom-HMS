using System.Net;
using HospitalManagementSystem.Data;
using HospitalManagementSystem.Models;

namespace HospitalManagementSystem.Web;

public sealed partial class HospitalWebServer
{
    private async Task<object> OperationsAsync(HttpListenerRequest req, string method, string path, HospitalRepository repo, UserSessionInfo u, int hospital)
    {
        var key = path["/api/work/".Length..];
        if (method == "GET")
        {
            if (key == "menu")
            {
                string[] views = ["dashboard", "patients", "doctors", "departments", "appointments", "admissions", "billing", "reports"];
                return new
                {
                    hospital,
                    profile = repo.Profile(u),
                    modules = repo.Menu(u),
                    roles = HospitalRepository.Roles.Where(r => r != HospitalRepository.Admin || u.Role == HospitalRepository.Super),
                    views = views.Where(r => HospitalRepository.CanUse(r, u.Role, false)),
                    write = views.Where(r => HospitalRepository.CanUse(r, u.Role, true)),
                    role = HospitalRepository.Role(u.Role),
                    overview = repo.Overview(u),
                    info = repo.PublicInfo()
                };
            }
            return key switch
            {
                "hospitals" when u.Role == HospitalRepository.Super => _repo.Hospitals(true),
                "staff" => repo.Staff(u),
                "audit" => repo.AuditTrail(u),
                "options" => repo.Options(u),
                "personal" => repo.Personal(u),
                "slots" when (HospitalRepository.CanUse("appointments", u.Role, false) || u.Role is "Employee" or "Patient") &&
                    int.TryParse(req.QueryString["doctor"], out int doctor) => repo.Availability(doctor, req.QueryString["date"] ?? ""),
                "history" when int.TryParse(req.QueryString["patient"], out int pid) && pid > 0 => repo.History(pid, u),
                _ => repo.Records(key, u)
            };
        }
        if (method != "POST") throw new UnauthorizedAccessException();
        var input = await ReadJsonBodyAsync<Command>(req);
        switch (key)
        {
            case "messages" when input.Action == "Send": return await repo.Dispatch(input, u, hospital);
            case "hospitals": _repo.Hospital(input, u); break;
            case "staff": repo.Account(input, u); break;
            case "personal": repo.Book(u, input); break;
            default: return new { id = repo.Execute(key, input, u) };
        }
        return new { success = true };
    }
}
