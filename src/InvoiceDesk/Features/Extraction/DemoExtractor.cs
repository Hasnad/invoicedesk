using System.Text.Json;
using InvoiceDesk.Features.Invoices;
using InvoiceDesk.Services;

namespace InvoiceDesk.Features.Extraction;

public record ExtractionInput(string Hash, string Path, string ContentType, string ProviderKind = "Demo fixture", string Model = "");
public record ExtractionResult(bool Recognized, Draft Candidate);
public interface IInvoiceExtractor
{
    Task<ExtractionResult> ExtractAsync(ExtractionInput input, CancellationToken ct = default);
}
public record Fixture(string File, string Sha256, string? Expected, bool Seed = true);

public class DemoExtractor(DataPaths paths) : IInvoiceExtractor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task<List<Fixture>> FixturesAsync(CancellationToken ct = default) =>
        JsonSerializer.Deserialize<List<Fixture>>(await File.ReadAllTextAsync(Path.Combine(paths.Samples, "manifest.json"), ct), Json)!;

    public async Task<ExtractionResult> ExtractAsync(ExtractionInput input, CancellationToken ct = default)
    {
        var fixture = (await FixturesAsync(ct)).SingleOrDefault(x => x.Sha256 == input.Hash && x.Expected is not null);
        if (fixture is null) return new(false, new Draft());
        var json = await File.ReadAllTextAsync(Path.Combine(paths.Samples, fixture.Expected!), ct);
        return new(true, JsonSerializer.Deserialize<Draft>(json, Json)!);
    }
}
