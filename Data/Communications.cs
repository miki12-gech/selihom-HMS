using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagementSystem.Models;

namespace HospitalManagementSystem.Data;

public sealed partial class HospitalRepository
{
    // Gateways are configured by the server operator. Browser input never selects an endpoint.
    private static readonly HttpClient Gateway = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 65536 };

    private static async Task<JsonElement?> SendGateway(string provider, object payload)
    {
        string? endpoint = Environment.GetEnvironmentVariable($"HMS_{provider}_URL");
        string? token = Environment.GetEnvironmentVariable($"HMS_{provider}_TOKEN");
        if (string.IsNullOrEmpty(endpoint) && string.IsNullOrEmpty(token)) return null;
        Require(Uri.TryCreate(endpoint, UriKind.Absolute, out var url) && url.Scheme == "https" && !string.IsNullOrEmpty(token), "Check gateway configuration.");
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await Gateway.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Require(result.ValueKind == JsonValueKind.Object, "Invalid gateway response.");
        return result;
    }

    internal async Task RegisterEmployee(Command input)
    {
        // Never activate from publicly knowable identity attributes. A local reviewer must verify ownership.
        try
        {
            var result = await SendGateway("ERP", new { hospital = input.Hospital, employeeId = input.Need("Employee ID"), email = input.Need("Email") });
            if (result.HasValue)
            {
                Require(result.Value.TryGetProperty("matched", out var matched) && matched.ValueKind == JsonValueKind.True,
                    "Employee information could not be verified.");
                if (result.Value.TryGetProperty("fullName", out var name) && name.ValueKind == JsonValueKind.String)
                    input.Fields["Full name"] = name.GetString()!;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException)
        {
            throw new ValidationException("Employee verification unavailable. Registration was not saved.");
        }
        AddUser(input, "Employee", true);
    }

    internal async Task<object> Dispatch(Command input, UserSessionInfo user, int hospital)
    {
        if (Role(user.Role) != Admin || input.Action != "Send") throw new UnauthorizedAccessException();
        var message = _db.RunInTransaction(c =>
        {
            var row = Read(c, "messages", input.Id);
            if (row.Status != "Draft" || row.Version != input.Version) throw new ConflictException("Message already submitted.");
            row.Status = "Sending";
            Save(c, row, user, "Submit");
            return row;
        });
        string status = "Unknown";
        try
        {
            var result = await SendGateway(message.Get("Channel").ToUpperInvariant(), new
            {
                hospital,
                recipient = message.Get("Recipient"),
                subject = message.Get("Subject"),
                body = message.Get("Message"),
                id = message.Id
            });
            if (result == null) status = "Not configured";
            else if (result.Value.TryGetProperty("accepted", out var accepted))
                status = accepted.ValueKind switch { JsonValueKind.True => "Accepted", JsonValueKind.False => "Rejected", _ => "Unknown" };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or ValidationException or FormatException)
        {
            status = "Unknown";
        }
        message.Status = status;
        _db.RunInTransaction(c => Save(c, message, user, status));
        return new { status };
    }
}
