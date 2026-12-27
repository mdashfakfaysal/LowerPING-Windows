using LowerPING;

internal static class RecoveryTests
{
    public static async Task Run()
    {
        static void Reject(Action act)
        {
            try { act(); }
            catch (IOException) { return; }
            throw new InvalidOperationException("Unsafe journal state was accepted.");
        }

        using var temp = new Temp();
        string path = Path.Combine(temp.Root, "transactions.json");
        File.WriteAllText(path, """{"Schema":1,"Pending":null,"Retained":[null],"Qos":null}""");
        Reject(() => { using var invalid = new Journal(temp.Root); });
        File.WriteAllText(path, """{"Schema":1,"Pending":null,"Retained":[null],"Retained":[],"Qos":null}""");
        Reject(() => { using var invalid = new Journal(temp.Root); });
        File.Delete(path);
        var entry = new JournalEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, "test", new Fake().Change);
        using (var journal = new Journal(temp.Root))
        {
            journal.Write(JournalState.Empty with { Pending = entry });
            Reject(() => journal.Write(JournalState.Empty with { Retained = [null!] }));
            Reject(() => journal.Write(JournalState.Empty with { Retained = Enumerable.Repeat(entry, 129).ToArray() }));
            Reject(() => journal.Write(JournalState.Empty with { Pending = entry with { Version = new string('a', 2_097_152) } }));
        }
        using (File.Open(Path.Combine(temp.Root, "transactions.next"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Reject(() => { using var blocked = new Journal(temp.Root); });
        using var reopened = new Journal(temp.Root);
        if (reopened.State.Pending != entry) throw new InvalidOperationException("Lost the original entry.");
        var policy = new TemporaryPolicy(Guid.NewGuid(), @"C:\test.exe", 1_000_000);
        var match = new Qos.PolicyState(policy.Path, policy.BitsPerSecond, 3);
        if (!Qos.Matches(policy, match) || Qos.Matches(policy, match with { Rate = 500_000 }) ||
            Qos.Matches(policy, match with { Path = @"C:\other.exe" }) || Qos.Matches(policy, match with { Protocol = 1 }))
            throw new InvalidOperationException("Policy identity was not checked.");

        // Captured on Windows 11 with a disposable 4 Mbps app rule requested as Both.
        var intent = Qos.PendingAppCap(@"C:\Lab\unused.exe", 4_000_000);
        var observed = new Qos.PolicyState(intent.Path, 4_000_000, 0, NetworkProfile: 7);
        reopened.Write(JournalState.Empty with { Qos = intent });
        var confirmed = Qos.Confirm(intent, observed);
        reopened.Write(JournalState.Empty with { Qos = confirmed });
        if (!Qos.Matches(confirmed, observed) || confirmed is not { Protocol: 0, NetworkProfile: 7 } ||
            Qos.Matches(confirmed, observed with { Protocol = 3 }) || Qos.Matches(confirmed, observed with { NetworkProfile = 0 }) ||
            Qos.Matches(confirmed, observed with { Dscp = 0 }) || Qos.Matches(confirmed, observed with { Rate = 500_000 }) ||
            Qos.Matches(confirmed, observed with { Path = policy.Path }) || Qos.Matches(confirmed, observed with { Extra = true }) ||
            Qos.Matches(intent, observed with { Protocol = 1 }) || Qos.Matches(intent, observed with { Protocol = 2 }) ||
            Qos.Matches(intent, observed with { NetworkProfile = 1 }) || Qos.Matches(policy, match with { Protocol = 0 }) ||
            !Qos.Matches(intent, observed with { Protocol = 3 }) || !Qos.Matches(intent, observed with { NetworkProfile = 0 }))
            throw new InvalidOperationException("The app cap did not preserve the provider's policy identity.");
        Reject(() => reopened.Write(JournalState.Empty with { Qos = confirmed with { Protocol = -1 } }));
        Reject(() => reopened.Write(JournalState.Empty with { Schema = 2, Policies = [confirmed] }));
        Console.WriteLine("      App cap protocol 0, profile 7, exact rollback identity and conflicting edits checked.");

        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Task<string> Guard(long created) => WindowsSettings.RunAsync(WindowsSettings.WriterGuard + "\n'active'", CancellationToken.None,
            ("LP_WRITER", Path.Combine(temp.Root, "transactions.next")), ("LP_PARENT", process.Id.ToString()), ("LP_CREATED", created.ToString()));
        if (await Guard(process.StartTime.ToUniversalTime().Ticks) != "active") throw new InvalidOperationException("Writer guard failed.");
        try { await Guard(1); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("original worker")) { return; }
        throw new InvalidOperationException("Stale worker identity accepted.");
    }
}
