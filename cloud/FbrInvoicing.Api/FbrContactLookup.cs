using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace FbrInvoicing.Api;

internal sealed class FbrContactLookup(HttpClient http, IConfiguration configuration)
{
    public async Task<LookupResult> FetchAsync(Guid companyId, string taxId, string kind, CancellationToken ct)
    {
        var token = configuration[$"FbrContactLookup:Companies:{companyId:D}:BearerToken"];
        if (string.IsNullOrWhiteSpace(token))
            return LookupResult.Failure(503, "FBR contact lookups are not configured for your company.");

        var registrationNo = taxId.Replace("-", "").Replace(" ", "");
        if (registrationNo.Length is not (7 or 9 or 13) || registrationNo.Any(ch => !char.IsAsciiDigit(ch)))
            return LookupResult.Failure(400, "Enter a valid NTN or CNIC before checking FBR.");

        var registration = kind == "registration";
        var date = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // PRAL DI API v1.12 sections 5.11 and 5.12 describe GET requests carrying these JSON objects.
        using var request = new HttpRequestMessage(HttpMethod.Get,
            registration ? "https://gw.fbr.gov.pk/dist/v1/Get_Reg_Type" : "https://gw.fbr.gov.pk/dist/v1/statl");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        request.Content = registration
            ? JsonContent.Create(new { Registration_No = registrationNo }, options: new JsonSerializerOptions())
            : JsonContent.Create(new { regno = registrationNo, date });
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return LookupResult.Failure(502, "FBR declined your company's credentials or access.");
            if (!response.IsSuccessStatusCode)
                return LookupResult.Failure(502, "FBR could not complete the lookup. Try again later.");

            using var body = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            var data = body.RootElement;
            if (registration)
            {
                var value = Read(data, "REGISTRATION_TYPE");
                var number = Read(data, "REGISTRATION_NO");
                var code = Read(data, "statuscode");
                if (number == registrationNo && string.Equals(value, "Registered", StringComparison.OrdinalIgnoreCase) && code == "00")
                    return new LookupResult("Registered");
                if (number == registrationNo && string.Equals(value, "Unregistered", StringComparison.OrdinalIgnoreCase) && code == "01")
                    return new LookupResult("Unregistered");
            }
            else
            {
                var value = Read(data, "status");
                var code = Read(data, "status code") ?? Read(data, "statuscode");
                if (value is { Length: > 0 and <= 80 } && code is { Length: > 0 and <= 24 })
                    return new LookupResult(value, code);
            }
            return LookupResult.Failure(502, "FBR returned a response the app could not verify.");
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException
            || (exception is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return LookupResult.Failure(502, "FBR could not be reached or returned an unreadable response. Try again later.");
        }
    }

    private static string? Read(JsonElement data, string name)
    {
        if (data.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in data.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                return DraftLine.Clean(property.Value.GetString());
        }
        return null;
    }

    internal sealed record LookupResult(string? Value = null, string? Code = null, string? Error = null, int HttpStatus = 200)
    {
        public static LookupResult Failure(int status, string error) => new(Error: error, HttpStatus: status);
    }
}
