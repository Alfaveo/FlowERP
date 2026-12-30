#nullable enable annotations

namespace FlowERP;

using System.Net.Http;
using System.Text.Json;

public static class OrsfClient
{
    private static readonly HttpClient Http = CompanyRegistry.Client("https://api.orsf.sk");
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static OrsfDto.Search.SearchResultDto? Search(string query, int limit = 5, int offset = 0)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;
        var response = Http.GetAsync($"/v1/search?q={Uri.EscapeDataString(query)}&limit={limit}&offset={offset}").GetAwaiter().GetResult();
        App.Log.Info($"ORSF result by name / {query}", response);
        response.EnsureSuccessStatusCode();
        return Read<OrsfDto.Search.SearchResultDto>(response);
    }

    public static OrsfDto.CompanyLookup.CompanyDto? GetByIco(string ico)
    {
        if (string.IsNullOrWhiteSpace(ico))
            return null;
        var response = Http.GetAsync($"/v1/companies/{Uri.EscapeDataString(ico)}").GetAwaiter().GetResult();
        App.Log.Info($"ORSF result by ico / {ico}", response);
        return response.IsSuccessStatusCode ? Read<OrsfDto.CompanyLookup.CompanyDto>(response) : null;
    }

    private static T? Read<T>(HttpResponseMessage response) where T : class
    {
        using var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
        return JsonSerializer.Deserialize<T>(stream, Json);
    }
}

public class OrsfDto
{
    public class Search
    {
        public record CompanyDto
        {
            public string Ico { get; set; }
            public string Name { get; set; }
            public string IcDph { get; set; }
            public string LegalForm { get; set; }
            public string Kind { get; set; }
            public string Register { get; set; }
            public string Status { get; set; }
            public string Nace { get; set; }
            public string Region { get; set; }
            public string City { get; set; }
            public int? EstablishedYear { get; set; }
            public bool IsVatPayer { get; set; }
        }

        public record SearchResultDto
        {
            public List<CompanyDto> Hits { get; set; } = [];
        }
    }

    public class CompanyLookup
    {
        public record ErrorDto
        {
            public int StatusCode { get; set; }
            public string Error { get; set; }
            public string Message { get; set; }
        }

        public record AddressDto
        {
            public string Id { get; set; }
            public string Street { get; set; }
            public string City { get; set; }
            public string Psc { get; set; }
            public string Region { get; set; }
            public string Country { get; set; }
            public string PostalCode { get; set; }
        }

        public record CompanyDto
        {
            public string CountryCode { get; set; }
            public string Ico { get; set; }
            public string Dic { get; set; }
            public string IcDph { get; set; }
            public string Name { get; set; }
            public string LegalForm { get; set; }
            public string Status { get; set; }
            public string Nace { get; set; }

            public string AddressId { get; set; }
            public DateTime? EstablishedOn { get; set; }

            public string Street { get; set; }
            public string City { get; set; }
            public string Psc { get; set; }

            public string Okres { get; set; }
            public string Kraj { get; set; }
            public string Obec { get; set; }

            public string Register { get; set; }
            public string RegisterOffice { get; set; }
            public string RegisterNumber { get; set; }

            public AddressDto Address { get; set; }
        }
    }
}
