#nullable enable annotations

namespace FlowERP;

using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

public static class AresClient
{
    private static readonly HttpClient Http = CompanyRegistry.Client("https://ares.gov.cz", ("Accept", "application/json"));
    private const string Subjects = "ekonomicke-subjekty-v-be/rest/ekonomicke-subjekty";

    public static AresDto.SubjektApiResponse? GetSubjectByIco(string ico)
    {
        try
        {
            using var response = Http.GetAsync($"{Subjects}/{ico}").GetAwaiter().GetResult();
            return response.StatusCode == System.Net.HttpStatusCode.NotFound ? null : Read<AresDto.SubjektApiResponse>(response);
        }
        catch (Exception ex)
        {
            App.Log.Error($"Error getting subject from ARES for ICO {ico}: {ex.Message}");
            return null;
        }
    }

    public static List<AresDto.SubjektApiResponse>? SearchSubjectsByName(string query, int limit = 10)
    {
        var body = JsonSerializer.Serialize(new { start = 0, pocet = limit, obchodniJmeno = query });
        using var response = Http.PostAsync($"{Subjects}/vyhledat", new StringContent(body, Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        return Read<AresDto.SubjectSearchApiResponse>(response)?.EkonomickeSubjekty;
    }

    private static T? Read<T>(HttpResponseMessage response) where T : class
    {
        if (response.IsSuccessStatusCode && response.Content?.Headers?.ContentType?.MediaType == "application/json")
            return response.Content.ReadFromJsonAsync<T>().GetAwaiter().GetResult();
        string text;
        try { text = response.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? ""; }
        catch (Exception) { text = ""; }
        App.Log.Error($"Invalid response from ARES: HTTP status code {response.StatusCode}, URL {response.RequestMessage?.RequestUri}, response:\n{text}");
        return null;
    }
}

public class AresDto
{
    public class Sidlo
    {
        public string nazevStatu { get; set; }
        public string nazevKraje { get; set; }
        public string nazevOkresu { get; set; }
        public string nazevObce { get; set; }
        public string nazevUlice { get; set; }
        public int cisloDomovni { get; set; }
        public int cisloOrientacni { get; set; }
        public string nazevMestskehoObvodu { get; set; }
        public string kodStatu { get; set; }
        public int psc { get; set; }
        public string textovaAdresa { get; set; }
    }

    public class SubjektApiResponse
    {
        public string Ico { get; set; }
        public string ObchodniJmeno { get; set; }
        public DateTime DatumVzniku { get; set; }
        public Sidlo sidlo { get; set; }
        public List<DalsiUdaje> dalsiUdaje { get; set; }
        public string dic { get; set; }
        public SeznamRegistraci seznamRegistraci { get; set; }
    }

    public class SeznamRegistraci
    {
        public string stavZdrojeDph { get; set; }
    }

    public class DalsiUdaje
    {
        public string spisovaZnacka { get; set; }
        public string pravniForma { get; set; }
    }

    public record SubjectSearchApiResponse
    {
        public int PocetCelkem { get; set; }
        public List<SubjektApiResponse> EkonomickeSubjekty { get; set; }
    }
}
