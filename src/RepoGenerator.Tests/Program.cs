using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using org.bidib.DecocderDB.RepoGenerator.Data;
using org.bidib.Net.Core.Services;
using System.Security.Cryptography;

var root = Path.Combine(Path.GetTempPath(), $"decoderdb-vehicles-{Guid.NewGuid():N}");
var source = Path.Combine(root, "repo");
var output = Path.Combine(root, "output");
var io = new IoService(NullLogger<IoService>.Instance);
var json = new JsonService(NullLoggerFactory.Instance);
var decoders = new DecoderRepository(io, json, NullLogger<DecoderRepository>.Instance);
var firmware = new FirmwareRepository(io, json, NullLogger<FirmwareRepository>.Instance);
var generator = new RepositoryGenerator(firmware, decoders, io, json, NullLogger<RepositoryGenerator>.Instance);

try
{
    Directory.CreateDirectory(source);
    Directory.CreateDirectory(Path.Combine(source, "vehicles", "icons"));
    File.WriteAllText(Path.Combine(source, "vehicles", "icons", "unrelated.json"), "{}");
    File.WriteAllText(Path.Combine(source, "vehicles", "vehicleDetails.json"), """
        {"version":{"created":"2020-01-01T00:00:00.000Z","lastUpdate":"2020-01-01T00:00:00.000Z"},"vehicles":[]}
        """);
    WriteVehicle("z-last", "Last");
    var file = WriteVehicle("a-first", "First");
    var original = File.ReadAllText(file);
    Generate();

    var manifest = ReadOutput("repository.json");
    Check((int)manifest["version"] == 7, "Existing manifest version must remain compatible.");
    foreach (var field in new[] { "decoder", "firmware", "image", "manufacturers", "decoderDetections" })
        Check(manifest[field] != null, $"Existing manifest field '{field}' must be retained.");
    var references = (JArray)manifest["vehicles"];
    Check(references.Count == 2, "Only vehicle definitions must be indexed.");
    Check((string)references[0]["id"] == "a-first", "Vehicle references must be sorted by id.");
    Check((string)references[0]["filename"] == "a-first.json", "Vehicle file name must match source.");
    Check((string)references[0]["link"] == "https://example.test/db/vehicles/a-first/a-first.json", "Vehicle URL must match layout.");
    Check((long)references[0]["fileSize"] == new FileInfo(file).Length, "Vehicle size must match source bytes.");
    Check(string.Equals((string)references[0]["sha1"], Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(file))),
        StringComparison.OrdinalIgnoreCase), "Vehicle hash must match source bytes.");
    Check(Math.Abs((DateTime.SpecifyKind((DateTime)references[0]["lastUpdate"], DateTimeKind.Utc) -
        File.GetLastWriteTimeUtc(file)).TotalMilliseconds) < 1,
        "Vehicle update date must match source.");
    Check(File.ReadAllText(file) == original, "Generating must not rewrite definitions.");

    var list = ReadOutput("vehicles", "vehicleDetails.json");
    Check((DateTime)list["version"]["created"] == new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        "Existing source list creation date must survive generation into a separate directory.");
    var summary = list["vehicles"][0];
    Check((string)summary["name"] == "First" && (string)summary["type"] == "car" &&
        (string)summary["gauge"] == "H0", "Summary must contain source metadata.");
    Check((double)summary["length"] == 120 && (string)summary["image"] == "front.png", "Optional metadata must survive.");
    Check((int)summary["functionCount"] == 1, "Function count must count entries, not the highest index.");
    Check(summary["functions"] == null && summary["images"] == null && summary["link"] == null,
        "Summary must match the vehicle list schema, without detail or sync fields.");
    var listText = File.ReadAllText(Path.Combine(output, "vehicles", "vehicleDetails.json"));
    Generate();
    Check(File.ReadAllText(Path.Combine(output, "vehicles", "vehicleDetails.json")) == listText,
        "An unchanged list must retain its timestamps and bytes.");
    File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(1));
    Generate();
    Check(JToken.DeepEquals(references[0], ReadOutput("repository.json")["vehicles"][0]),
        "Unchanged source bytes must retain sync metadata despite checkout timestamps.");

    var changed = JObject.Parse(original);
    changed["name"] = "Updated";
    changed["images"] = JArray.Parse("""["side.png","front.png"]""");
    changed.Remove("length");
    ((JArray)changed["functions"]).Clear();
    File.WriteAllText(file, changed.ToString());
    Generate();
    var updated = ReadOutput("vehicles", "vehicleDetails.json");
    Check((string)updated["vehicles"][0]["name"] == "Updated" &&
        (int)updated["vehicles"][0]["functionCount"] == 0, "Summary must refresh from source.");
    Check((string)updated["vehicles"][0]["image"] == "side.png" && updated["vehicles"][0]["length"] == null,
        "Summary must use the first image and omit removed optional metadata.");
    ((JArray)changed["images"]).Clear();
    File.WriteAllText(file, changed.ToString());
    Generate();
    Check(ReadOutput("vehicles", "vehicleDetails.json")["vehicles"][0]["image"] == null,
        "Vehicles without images must have no summary image.");
    Check(JToken.DeepEquals(list["version"]["created"], updated["version"]["created"]),
        "Regeneration must preserve the list creation date.");

    generator.Generate(source, "https://example.test/db", source);
    Generate();
    Check(((JArray)ReadOutput("repository.json")["vehicles"]).Count == 2,
        "In-place generated list must not be indexed as a vehicle.");
    var validOutput = File.ReadAllText(Path.Combine(output, "repository.json"));
    foreach (var invalid in new[]
    {
        new Action<JObject>(v => v.Remove("name")),
        v => v["id"] = "wrong-folder",
        v => v["gauge"] = "invalid",
        v => v["length"] = -1,
        v => v["functions"][0]["index"] = 29,
        v => v["functions"][0]["lockable"] = null,
        v => v["lookupKey"] = JArray.Parse("""[{"cv":0,"value":256}]""")
    })
    {
        var vehicle = JObject.Parse(original);
        invalid(vehicle);
        File.WriteAllText(file, vehicle.ToString());
        try
        {
            Generate();
            throw new Exception("Invalid vehicle source must fail generation.");
        }
        catch (InvalidDataException)
        {
            Check(File.ReadAllText(Path.Combine(output, "repository.json")) == validOutput,
                "Invalid input must not replace the published manifest.");
        }
    }

    File.WriteAllText(file, original);
    Directory.Delete(Path.Combine(source, "vehicles", "z-last"), true);
    Generate();
    Check(((JArray)ReadOutput("vehicles", "vehicleDetails.json")["vehicles"]).Count == 1,
        "Removed vehicle must disappear from the generated list.");
    Directory.Delete(Path.Combine(source, "vehicles"), true);
    Generate();
    Check(((JArray)ReadOutput("repository.json")["vehicles"]).Count == 0 &&
        ((JArray)ReadOutput("vehicles", "vehicleDetails.json")["vehicles"]).Count == 0,
        "Repositories without vehicles must still generate successfully.");
    Console.WriteLine("Vehicle generation regression checks passed.");
}
finally
{
    Directory.Delete(root, true);
}

void Generate() => generator.Generate(output, "https://example.test/db/", source);

JObject ReadOutput(params string[] parts) =>
    JObject.Parse(File.ReadAllText(Path.Combine([output, .. parts])));

string WriteVehicle(string id, string name)
{
    var directory = Path.Combine(source, "vehicles", id);
    Directory.CreateDirectory(directory);
    var file = Path.Combine(directory, $"{id}.json");
    File.WriteAllText(file, $$"""
        {
          "id": "{{id}}", "name": "{{name}}", "type": "car", "gauge": "H0",
          "length": 120, "images": ["front.png", "side.png"],
          "functions": [
            {"index": 5, "lockable": false, "icon": "lib:light_off",
             "descriptions": [{"language": "en", "text": "Light"}]}
          ]
        }
        """);
    return file;
}

void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
