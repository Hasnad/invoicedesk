using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InvoiceDesk.Data;
using InvoiceDesk.Features.Extraction;
using InvoiceDesk.Features.Invoices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SkiaSharp;

namespace InvoiceDesk.Tests;

public class ImageIntakeTests
{
    [Theory]
    [InlineData("northstar-scan.png", "image/png", "Northstar Studio")]
    [InlineData("cedar-scan.jpg", "image/jpeg", "Cedar Office")]
    public async Task ValidImagesRetainTypeDimensionsHashAndFixtureReview(string name, string mime, string supplier)
    {
        await using var s = new Store(); await s.Init();
        await using var file = File.OpenRead(Path.Combine(s.Paths.Samples, name));
        var upload = await s.Service.UploadAsync(file, name, mime); await s.Queue.RunOneAsync();
        var d = (await s.Service.GetAsync(upload.Id))!;
        Assert.Equal(mime, d.Invoice.ContentType); Assert.Equal(900, d.Invoice.PixelWidth); Assert.Equal(1250, d.Invoice.PixelHeight);
        Assert.Equal(0, d.Invoice.PageCount); Assert.Equal(supplier, d.Revision.SupplierName);
        Assert.StartsWith("Demo extraction", d.Invoice.ExtractionKind);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(s.Paths.Samples, name));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(s.Paths.Documents, d.Invoice.StoredKey)));
        var edited = Draft.From(d.Revision); edited.SupplierName = "Reviewed image supplier";
        await s.Service.SaveAsync(upload.Id, edited, d.Invoice.Version, false);
        var duplicate = await s.Service.UploadAsync(new MemoryStream(bytes), "../../renamed" + Path.GetExtension(name), mime);
        Assert.True(duplicate.Duplicate); Assert.Equal(upload.Id, duplicate.Id);
        Assert.Equal("Reviewed image supplier", (await s.Service.GetAsync(upload.Id))!.Revision.SupplierName);
        await using var db = s.CreateDbContext(); Assert.Single(await db.Jobs.ToListAsync());
    }

    [Fact]
    public async Task UnknownImageStaysEmptyAndMissingAmountsRemainNullAcrossSave()
    {
        await using var s = new Store(); await s.Init();
        await using var file = File.OpenRead(Path.Combine(s.Paths.Samples, "unknown-scan.png"));
        var upload = await s.Service.UploadAsync(file, "unknown.png", "image/png"); await s.Queue.RunOneAsync();
        var d = (await s.Service.GetAsync(upload.Id))!;
        Assert.StartsWith("Manual entry", d.Invoice.ExtractionKind); Assert.Empty(d.Revision.SupplierName); Assert.Null(d.Revision.Total);
        var draft = Draft.From(d.Revision); draft.SupplierName = "Human entered supplier";
        await s.Service.SaveAsync(upload.Id, draft, d.Invoice.Version, false);
        d = (await s.Service.GetAsync(upload.Id))!; Assert.Null(d.Revision.Tax); Assert.Null(d.Revision.Total);
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.SaveAsync(upload.Id, draft, d.Invoice.Version, true));
    }

    [Theory]
    [InlineData("bad.png", "image/png", "not an image")]
    [InlineData("bad.jpg", "image/jpeg", "not an image")]
    [InlineData("bad.svg", "image/svg+xml", "<svg onload='alert(1)' />")]
    [InlineData("bad.png", "image/jpeg", "not an image")]
    public async Task InvalidImagesNeverCreateInvoiceJobOrFile(string filename, string mime, string bytes)
    {
        await using var s = new Store(); await s.Init();
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes(bytes)), filename, mime));
        await using var db = s.CreateDbContext(); Assert.Empty(await db.Invoices.ToListAsync()); Assert.Empty(await db.Jobs.ToListAsync());
        Assert.False(Directory.Exists(s.Paths.Documents));
    }

    [Fact]
    public async Task FullDecodeRejectsTruncatedImagesAndSignatureSpoofing()
    {
        await using var s = new Store(); await s.Init();
        foreach (var (filename, mime) in new[] { ("northstar-scan.png", "image/png"), ("cedar-scan.jpg", "image/jpeg") })
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(s.Paths.Samples, filename));
            await Assert.ThrowsAsync<InvoiceException>(() => s.Service.UploadAsync(new MemoryStream(bytes[..(bytes.Length / 2)]), filename, mime));
            await Assert.ThrowsAsync<InvoiceException>(() => s.Service.UploadAsync(new MemoryStream(bytes), mime == "image/png" ? "bad.jpg" : "bad.png", mime == "image/png" ? "image/jpeg" : "image/png"));
        }
    }

    [Theory]
    [InlineData(5001, 4000)]
    [InlineData(12001, 1)]
    public void OversizedDecodedDimensionsAreRejectedBeforePixelAllocation(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height); bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        var ex = Assert.Throws<InvoiceException>(() => DocumentValidator.Validate(encoded.ToArray(), "large.png", "image/png", default));
        Assert.Contains("20 megapixels", ex.Message);
    }

    [Fact]
    public async Task DuplicateCannotChangeDemoJobIntoLiveSubmission()
    {
        await using var s = new Store(); await s.Init();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(s.Paths.Samples, "northstar-scan.png"));
        var original = await s.Service.UploadAsync(new MemoryStream(bytes), "invoice.png", "image/png");
        var configured = new InvoiceService(s, s.Paths, TimeProvider.System, new() { LiveEnabled = true, ApiKey = "test-key-only", Model = "configured-model" }, s.Access);
        var duplicate = await configured.UploadAsync(new MemoryStream(bytes), "invoice.png", "image/png", live: true);
        Assert.True(duplicate.Duplicate); Assert.Equal(original.Id, duplicate.Id);
        var detail = (await configured.GetAsync(original.Id))!;
        Assert.Equal("Demo fixture", detail.Job!.ProviderKind); Assert.Empty(detail.Job.Model); Assert.Empty(detail.Attempts);
    }

    [Fact]
    public void AnimatedPngIsRejected()
    {
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAACAAAAAgAAAAAAAAAAAAEACgAA6FTcAAAAABZJREFUeJxj/M/AwMDAwMTAwMDAwAAADR0BA2rCm+kAAAAaZmNUTAAAAAEAAAACAAAAAgAAAAAAAAAAAAEACgAAcyc21AAAABpmZEFUAAAAAnicY2Rg+M/AwMDEwMDAwMAAAAsfAQM5oA0PAAAAAElFTkSuQmCC");
        Assert.Throws<InvoiceException>(() => DocumentValidator.Validate(bytes, "animated.png", "image/png", default));
    }

    [Fact]
    public async Task ExplicitLiveIntakeRequiresServerReadinessButDemoNeverDoes()
    {
        await using var s = new Store(); await s.Init();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(s.Paths.Samples, "northstar-scan.png"));
        await Assert.ThrowsAsync<InvoiceException>(() => s.Service.UploadAsync(new MemoryStream(bytes), "scan.png", "image/png", live: true));
        Assert.Empty(await s.Service.ListAsync());
        var result = await s.Service.UploadAsync(new MemoryStream(bytes), "scan.png", "image/png");
        Assert.Equal("Demo fixture", (await s.Service.GetAsync(result.Id))!.Job!.ProviderKind);
    }
}

public class StructuredProviderTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Calls++; return send(request, ct); }
    }
    private static ExtractionOptions Options() => new() { LiveEnabled = true, ApiKey = "test-key-only", Model = "configured-vision-model" };
    private static JsonObject Candidate() => JsonSerializer.SerializeToNode(RulesTests.Valid(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
    private static HttpResponseMessage Response(JsonNode? candidate = null, string? text = null) => new(HttpStatusCode.OK)
    {
        Content = JsonContent(new { status = "completed", output = new[] { new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = text ?? (candidate ?? Candidate()).ToJsonString() } } } } })
    };
    private static StringContent JsonContent(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
    private static ExtractionInput Input(Store s, string file = "northstar.pdf") => new(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(s.Paths.Samples, file)))), Path.Combine(s.Paths.Samples, file), file.EndsWith(".pdf") ? "application/pdf" : file.EndsWith(".png") ? "image/png" : "image/jpeg", "OpenAI", Options().Model);

    [Theory]
    [InlineData("northstar.pdf", "input_file")]
    [InlineData("northstar-scan.png", "input_image")]
    [InlineData("cedar-scan.jpg", "input_image")]
    public async Task RequestUsesBoundedStructuredOutputWithoutToolsAndPreservesDocumentValues(string file, string attachmentType)
    {
        await using var s = new Store();
        var handler = new Handler(async (request, ct) =>
        {
            Assert.Equal(OpenAiExtractor.Endpoint, request.RequestUri); Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)); var root = body.RootElement;
            Assert.False(root.GetProperty("store").GetBoolean()); Assert.Equal(4096, root.GetProperty("max_output_tokens").GetInt32());
            Assert.False(root.TryGetProperty("tools", out _)); Assert.Contains("untrusted", root.GetProperty("instructions").GetString());
            var format = root.GetProperty("text").GetProperty("format"); Assert.True(format.GetProperty("strict").GetBoolean());
            Assert.False(format.GetProperty("schema").GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(attachmentType, root.GetProperty("input")[0].GetProperty("content")[1].GetProperty("type").GetString());
            var candidate = Candidate(); candidate["total"] = 99; // Provider must not silently repair discrepancies.
            return Response(candidate);
        });
        using var client = new HttpClient(handler);
        var result = await new OpenAiExtractor(client, Options()).ExtractAsync(Input(s, file));
        Assert.True(result.Recognized); Assert.Equal(99, result.Candidate.Total);
        Assert.Contains(Money.Validate(result.Candidate), i => i.Field == "Total"); Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task MissingAmountsPersistAsNullAndLiveProvenanceDoesNotApproveThem()
    {
        await using var s = new Store(); await s.Init();
        var candidate = Candidate(); candidate["tax"] = null; candidate["supplierName"] = null;
        var handler = new Handler((_, _) => Task.FromResult(Response(candidate))); using var client = new HttpClient(handler);
        var live = new OpenAiExtractor(client, Options()); var router = new ExtractionRouter(s.Extractor, live);
        var service = new InvoiceService(s, s.Paths, TimeProvider.System, Options(), s.Access);
        await using var source = File.OpenRead(Path.Combine(s.Paths.Samples, "northstar.pdf"));
        var upload = await service.UploadAsync(source, "invoice.pdf", "application/pdf", live: true);
        var queue = new ExtractionQueue(s, router, TimeProvider.System, new(), s.Paths); Assert.True(await queue.RunOneAsync());
        var detail = (await service.GetAsync(upload.Id))!;
        Assert.Equal("OpenAI", detail.Job!.ProviderKind); Assert.Equal(Options().Model, detail.Job.Model);
        Assert.StartsWith("Live extraction", detail.Invoice.ExtractionKind); Assert.Equal("Draft", detail.Revision.State);
        Assert.Null(detail.Revision.Tax); Assert.Empty(detail.Revision.SupplierName);
        Assert.Equal("OpenAI", Assert.Single(detail.Attempts).ProviderKind); Assert.Equal("invoice-v1", detail.Attempts[0].SchemaVersion);
        await Assert.ThrowsAsync<InvoiceException>(() => service.SaveAsync(upload.Id, Draft.From(detail.Revision), detail.Invoice.Version, true));
        var draft = Draft.From(detail.Revision); draft.SupplierName = "Human verified"; draft.Tax = 0;
        await service.SaveAsync(upload.Id, draft, detail.Invoice.Version, true); Assert.NotNull(await service.ExportAsync(upload.Id, 1));
        Assert.DoesNotContain(detail.Activity, a => a.Result.Contains("test-key-only"));
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("wrong-number-type")]
    [InlineData("invalid-date")]
    [InlineData("invalid-precision")]
    [InlineData("oversized-field")]
    [InlineData("too-many-lines")]
    [InlineData("null-line")]
    [InlineData("null-lines")]
    [InlineData("duplicate")]
    [InlineData("malformed")]
    public async Task InvalidSchemaIsPermanentAndNeverBecomesSuccess(string defect)
    {
        await using var s = new Store(); var candidate = Candidate(); string? text = null;
        switch (defect)
        {
            case "extra": candidate["destinationUrl"] = "https://untrusted.example/"; break;
            case "missing": candidate.Remove("tax"); break;
            case "wrong-number-type": candidate["total"] = "1.01"; break;
            case "invalid-date": candidate["invoiceDate"] = "October 1"; break;
            case "invalid-precision": candidate["total"] = .001m; break;
            case "oversized-field": candidate["supplierName"] = new string('a', 201); break;
            case "too-many-lines": var item = candidate["lines"]![0]!.DeepClone(); candidate["lines"] = new JsonArray(Enumerable.Range(0, 101).Select(_ => item.DeepClone()).ToArray()); break;
            case "null-line": candidate["lines"] = new JsonArray((JsonNode?)null); break;
            case "null-lines": candidate["lines"] = null; break;
            case "duplicate": text = candidate.ToJsonString().Replace("\"tax\":0", "\"tax\":0,\"tax\":1"); break;
            case "malformed": text = "not JSON secret document"; break;
        }
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(Response(candidate, text))));
        var error = await Assert.ThrowsAsync<ExtractionFailure>(() => new OpenAiExtractor(client, Options()).ExtractAsync(Input(s)));
        Assert.Equal(ExtractionError.InvalidOutput, error.Code); Assert.False(error.Transient); Assert.DoesNotContain("secret", error.Message);
    }

    [Theory]
    [InlineData("refusal", ExtractionError.Refused)]
    [InlineData("incomplete", ExtractionError.InvalidOutput)]
    [InlineData("wrong-type", ExtractionError.InvalidOutput)]
    [InlineData("tool-call", ExtractionError.InvalidOutput)]
    public async Task RefusalIncompleteAndUnexpectedEnvelopesAreNotAccepted(string type, ExtractionError expected)
    {
        await using var s = new Store();
        var body = type switch
        {
            "refusal" => "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"refusal\",\"refusal\":\"private body\"}]}]}",
            "incomplete" => "{\"status\":\"incomplete\",\"output\":[]}",
            "tool-call" => "{\"status\":\"completed\",\"output\":[{\"type\":\"function_call\"}]}",
            _ => "{\"status\":9,\"output\":[]}"
        };
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) })));
        var ex = await Assert.ThrowsAsync<ExtractionFailure>(() => new OpenAiExtractor(client, Options()).ExtractAsync(Input(s)));
        Assert.Equal(expected, ex.Code); Assert.False(ex.Transient);
    }

    [Theory]
    [InlineData(401, false, ExtractionError.MissingCredentials)]
    [InlineData(403, false, ExtractionError.MissingCredentials)]
    [InlineData(400, false, ExtractionError.ProviderRejected)]
    [InlineData(302, false, ExtractionError.ProviderRejected)]
    [InlineData(429, true, ExtractionError.Unavailable)]
    [InlineData(500, true, ExtractionError.Unavailable)]
    public async Task HttpErrorsHaveSafeRetryClassification(int status, bool transient, ExtractionError expected)
    {
        await using var s = new Store();
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("private provider diagnostic with secret") })));
        var ex = await Assert.ThrowsAsync<ExtractionFailure>(() => new OpenAiExtractor(client, Options()).ExtractAsync(Input(s)));
        Assert.Equal(expected, ex.Code); Assert.Equal(transient, ex.Transient); Assert.DoesNotContain("secret", ex.Message);
    }

    [Fact]
    public async Task MissingConfigurationAndConfiguredDemoMakeNoNetworkCalls()
    {
        await using var s = new Store(); var handler = new Handler((_, _) => throw new Exception("Network must not be called")); using var client = new HttpClient(handler);
        var ex = await Assert.ThrowsAsync<ExtractionFailure>(() => new OpenAiExtractor(client, new()).ExtractAsync(Input(s)));
        Assert.Equal(ExtractionError.MissingCredentials, ex.Code);
        var router = new ExtractionRouter(s.Extractor, new(client, Options()));
        var fixture = (await s.Extractor.FixturesAsync()).Single(f => f.File == "northstar-scan.png");
        Assert.True((await router.ExtractAsync(Input(s, fixture.File) with { Hash = fixture.Sha256, ProviderKind = "Demo fixture" })).Recognized);
        Assert.False((await router.ExtractAsync(Input(s) with { Hash = "unknown", ProviderKind = "Demo fixture" })).Recognized);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task TransportFailureAndProviderDeadlineHaveSafeTransientCodes()
    {
        await using var s = new Store();
        using (var client = new HttpClient(new Handler((_, _) => throw new HttpRequestException("private transport diagnostic"))))
        {
            var ex = await Assert.ThrowsAsync<ExtractionFailure>(() => new OpenAiExtractor(client, Options()).ExtractAsync(Input(s)));
            Assert.Equal(ExtractionError.Unavailable, ex.Code); Assert.True(ex.Transient);
        }
        using (var client = new HttpClient(new Handler((_, _) => throw new OperationCanceledException("private deadline diagnostic"))))
        {
            var ex = await Assert.ThrowsAsync<ExtractionFailure>(() => new OpenAiExtractor(client, Options()).ExtractAsync(Input(s)));
            Assert.Equal(ExtractionError.Timeout, ex.Code); Assert.True(ex.Transient);
        }
    }

    private sealed class Unseekable(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public async Task UnknownLengthOutputAndChangedSourceAreRejectedWithoutSendingChangedData()
    {
        await using var s = new Store();
        var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StreamContent(new Unseekable(new byte[OpenAiExtractor.MaxResponseBytes + 1])) }));
        using var client = new HttpClient(handler);
        var provider = new OpenAiExtractor(client, Options());
        var huge = await Assert.ThrowsAsync<ExtractionFailure>(() => provider.ExtractAsync(Input(s)));
        Assert.Equal(ExtractionError.InvalidOutput, huge.Code);
        var changed = await Assert.ThrowsAsync<ExtractionFailure>(() => provider.ExtractAsync(Input(s) with { Hash = "changed-after-upload" }));
        Assert.Equal(ExtractionError.UnsupportedDocument, changed.Code); Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task CancellationPropagatesAndOversizedResponsesAreRejected()
    {
        await using var s = new Store(); using var stop = new CancellationTokenSource();
        using (var client = new HttpClient(new Handler((_, ct) => { stop.Cancel(); ct.ThrowIfCancellationRequested(); throw new InvalidOperationException(); })))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new OpenAiExtractor(client, Options()).ExtractAsync(Input(s), stop.Token));
        using var large = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('a', OpenAiExtractor.MaxResponseBytes + 1)) })));
        var ex = await Assert.ThrowsAsync<ExtractionFailure>(() => new OpenAiExtractor(large, Options()).ExtractAsync(Input(s)));
        Assert.Equal(ExtractionError.InvalidOutput, ex.Code); Assert.False(ex.Transient);
    }
}

public class ImageMigrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpgradeRetainsExistingExportsAndGivesQueuedPdfJobsCompatibleDefaults(bool approved)
    {
        await using var s = new Store(); var id = Guid.NewGuid(); var revision = Guid.NewGuid(); var job = Guid.NewGuid();
        var bytes = await File.ReadAllBytesAsync(Path.Combine(s.Paths.Samples, "northstar.pdf"));
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Directory.CreateDirectory(s.Paths.Documents); await File.WriteAllBytesAsync(Path.Combine(s.Paths.Documents, "legacy.pdf"), bytes);
        await using (var db = s.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261203221705_DurableExtraction");
            var extractionState = approved ? "NeedsReview" : "Queued"; var reviewState = approved ? "Approved" : "Draft"; var jobState = approved ? "Completed" : "Queued";
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Invoices (Id,FileHash,StoredKey,OriginalName,ReceivedUtc,ExtractionState,ExtractionKind,PageCount,CurrentRevision,Version) VALUES ({id},{hash},'legacy.pdf','legacy.pdf',{DateTime.UtcNow},{extractionState},'Demo extraction',1,1,'legacy-version')");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Revisions (Id,InvoiceId,Number,State,SupplierName,SupplierEmail,InvoiceNumber,InvoiceDate,Currency,Subtotal,Tax,Discount,Total) VALUES ({revision},{id},1,{reviewState},'Fictional Works','billing@works.example','FW-01','2026-10-01','USD',101,0,0,101)");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Lines (Id,RevisionId,Position,Description,Quantity,UnitPrice,LineTotal) VALUES ({Guid.NewGuid()},{revision},0,'Consulting',10000,10050,101)");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Jobs (Id,InvoiceId,RevisionId,State,Attempts,NextAttemptUtc,LeaseToken,ExpectedVersion,ErrorCode) VALUES ({job},{id},{revision},{jobState},0,{DateTime.UtcNow.AddMinutes(-1)},'','legacy-version','')");
            if (approved)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Exports (Id,RevisionId,Content,CreatedUtc) VALUES ({Guid.NewGuid()},{revision},'immutable legacy CSV bytes',{DateTime.UtcNow})");
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Attempts (JobId,LeaseToken,ProviderKind,StartedUtc,EndedUtc,ResultCode) VALUES ({job},'old-lease','Demo fixture',{DateTime.UtcNow},{DateTime.UtcNow},'FixtureMatched')");
            }
            await db.Database.MigrateAsync();
        }
        var detail = (await s.Service.GetAsync(id))!;
        Assert.Equal("application/pdf", detail.Invoice.ContentType); Assert.Equal("Demo fixture", detail.Job!.ProviderKind);
        Assert.Equal(1.01m, detail.Revision.Total); Assert.Equal(1.005m, detail.Revision.Lines.Single().UnitPrice);
        if (approved)
        {
            Assert.Equal("invoice-v1", Assert.Single(detail.Attempts).SchemaVersion);
            Assert.Equal("immutable legacy CSV bytes", await s.Service.ExportAsync(id, 1));
            Assert.False(await s.Queue.RunOneAsync());
        }
        else
        {
            Assert.True(await s.Queue.RunOneAsync()); detail = (await s.Service.GetAsync(id))!;
            Assert.Equal("Northstar Studio", detail.Revision.SupplierName); Assert.Equal("Completed", detail.Job!.State);
        }
    }
}
