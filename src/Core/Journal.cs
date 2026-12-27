using System.Text.Json;
using System.Text.Json.Serialization;

namespace LowerPING;

public record Change(DriverAdapter Adapter, string Keyword, string Original, string Applied);
public record JournalEntry(Guid Id, DateTimeOffset Created, string Version, Change Change);
public enum PolicyRole { Legacy, Exemption, DefaultCap, AppCap }
public record TemporaryPolicy(Guid Id, string Path, ulong BitsPerSecond, PolicyRole Role = PolicyRole.Legacy,
    int RateDivisor = 1, int Protocol = 3, int NetworkProfile = 0);
public record ScanOriginal(Guid Adapter, [property: JsonRequired] bool Streaming, [property: JsonRequired] bool Background,
    [property: JsonRequired] bool StreamingRequested, [property: JsonRequired] bool BackgroundRequested);
public record JournalState(int Schema, [property: JsonRequired] JournalEntry? Pending, JournalEntry[] Retained,
    [property: JsonRequired] TemporaryPolicy? Qos = null, TemporaryPolicy[]? Policies = null, ScanOriginal? Scan = null)
{
    public static JournalState Empty { get; } = new(1, null, []);
    [JsonIgnore] public bool HasTemporary => Qos != null || Policies is { Length: > 0 } || Scan != null;

    internal JournalState Temporary(TemporaryPolicy[] policies, ScanOriginal? scan) =>
        this with { Schema = policies.Length == 0 && scan == null ? 1 : 2,
            Policies = policies.Length == 0 && scan == null ? null : policies, Scan = scan };
}

public sealed class Journal : IDisposable
{
    private static readonly JsonSerializerOptions Options = new() { AllowDuplicateProperties = false };
    private const int MaximumBytes = 2 * 1024 * 1024;
    private readonly FileStream lease;
    private readonly string file;
    private readonly string temporary;
    public JournalState State { get; private set; }

    public Journal(string directory)
    {
        var info = new DirectoryInfo(directory);
        if (!info.Exists || !LocalPath.NoReparsePoints(info)) throw new IOException("The recovery directory is unavailable or redirects elsewhere.");
        file = Path.Combine(directory, "transactions.json");
        temporary = Path.Combine(directory, "transactions.next");
        string lockPath = Path.Combine(directory, "transactions.lock");
        foreach (string path in new[] { file, temporary, lockPath })
            if (File.Exists(path) && !LocalPath.NoReparsePoints(new FileInfo(path))) throw new IOException("The recovery directory contains redirected files.");
        lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            // A management child can still be finishing a write after the original worker exits.
            using var writer = File.Open(temporary, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            try
            {
                using var input = File.OpenRead(file);
                if (input.Length > MaximumBytes) throw new IOException("The recovery journal exceeds its size limit.");
                State = JsonSerializer.Deserialize<JournalState>(input, Options) ?? throw new IOException("Empty journal.");
                Validate(State);
            }
            catch (FileNotFoundException) { State = JournalState.Empty; }
            catch (JsonException ex) { throw new IOException("Invalid recovery journal.", ex); }
        }
        catch { lease.Dispose(); throw; }
    }

    private static void Validate(JournalState state)
    {
        static bool Valid(JournalEntry? e) => e is { Id: var id, Change: { Adapter: { Id: var adapter }, Keyword.Length: > 0,
            Original.Length: > 0, Applied.Length: > 0 } } && id != Guid.Empty && adapter != Guid.Empty;
        var policies = state.Policies ?? [];
        if (state.Schema switch
            {
                1 => state.Policies != null || state.Scan != null,
                2 => state.Policies == null || policies.Length > 2,
                _ => true
            } || state.Qos is { } old && (old.Role is not (PolicyRole.Legacy or PolicyRole.AppCap) || !LowerPING.Qos.Valid(old)) ||
            policies.Any(p => p == null || p.Role is not (PolicyRole.Exemption or PolicyRole.DefaultCap) || !LowerPING.Qos.Valid(p) || p.Id == state.Qos?.Id) ||
            policies.DistinctBy(p => p.Id).Count() != policies.Length || policies.DistinctBy(p => p.Role).Count() != policies.Length ||
            state.Scan is { } scan && (scan.Adapter == Guid.Empty || scan.Streaming && scan.StreamingRequested ||
                !scan.Background && scan.BackgroundRequested || !scan.StreamingRequested && !scan.BackgroundRequested) ||
            state.Retained is not { Length: <= 128 } || !state.Retained.All(Valid) ||
            state.Pending is not null && !Valid(state.Pending))
            throw new IOException("Unknown or invalid recovery journal.");
    }

    public void Write(JournalState state)
    {
        Validate(state);
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            JsonSerializer.Serialize(stream, state);
            if (stream.Length > MaximumBytes) throw new IOException("The recovery journal exceeds its size limit.");
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, file, overwrite: true);
        State = state;
    }

    public void Dispose() => lease.Dispose();
}
