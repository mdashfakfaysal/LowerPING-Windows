using System.Net;
using LowerPING;

// An opt-in device check. It is never part of the default test run or the installer.
internal static class WifiRollbackLab
{
    internal static async Task<int> Run(Guid id, bool apply)
    {
        var reference=IPAddress.Parse("1.1.1.1");
        var path=Network.Path(reference);
        if(path?.Adapter.Id!=id || path.Adapter.Type!="Wireless80211" || path.Gateway==null)
            throw new InvalidOperationException("The specified Wi-Fi adapter is not the active route.");
        var initial=Wlan.Read(id) ?? throw new InvalidOperationException("No readable association.");
        using var watch=WlanWatch.TryStart(id) ?? throw new InvalidOperationException("No link change notifications.");
        using var observer=new Wlan.ScanClient(id);
        (bool Background,bool Streaming) Read(IScanClient client)=>
            (client.Read(ScanOption.Background),client.Read(ScanOption.Streaming));
        void Check(string label,bool expectedBackground,bool expectedStreaming)
        {
            using var reader=new Wlan.ScanClient(id);
            var state=Read(reader);
            var independent=Read(observer);
            Console.WriteLine($"{label} background={state.Background} streaming={state.Streaming} observer agrees={state==independent}");
            if(state!=independent || state!=(expectedBackground,expectedStreaming))
                throw new InvalidOperationException("Unexpected scan state. Do not retry or apply more changes.");
        }
        void Guard()
        {
            if(Protection.RunningGame(null)!=null || Network.Path(reference) is not {} current ||
                current.Adapter.Id!=id || current.Gateway!=path.Gateway || current.Source!=path.Source ||
                watch.Changes!=0 || Wlan.Read(id)?.Bssid!=initial.Bssid)
                throw new InvalidOperationException("Protected game or a change in connection. Stop the trial.");
        }
        Guard();
        Check("Original",true,false);
        if(!apply) return 0;
        var folder=Directory.CreateTempSubdirectory("LowerPING-rollback-");
        bool clean=false;
        ConsoleCancelEventHandler handler=(_,args)=>args.Cancel=true;
        Console.CancelKeyPress+=handler;
        try
        {
            using(var journal=new Journal(folder.FullName))
            {
                var lease=new TweakLease(journal,new WindowsTweakDevice());
                const TweakKind scan=TweakKind.ScanBlocker;
                try
                {
                    await lease.Preflight(scan,id,default);
                    Check("Before write",true,false);
                    await lease.Apply(scan,id,[],Guard,default);
                    if(!lease.Pending(scan)) throw new IOException("Expected a journal entry.");
                    Check("Applied",false,true);
                    await Task.Delay(1250);
                    Guard();
                    await lease.Verify(scan,default);
                }
                finally
                {
                    try { await lease.Restore(scan,default); }
                    finally { Check("After explicit rollback",true,false); }
                }
            }
            await Task.Delay(10000);
            Check("After 10 seconds",true,false);
            Guard();
            using(var reopened=new Journal(folder.FullName))
            {
                if(reopened.State.HasTemporary || reopened.State.Pending!=null || reopened.State.Retained.Length>0)
                    throw new IOException("Recovery journal is not clear.");
            }
            clean=true;
            Console.WriteLine("PASS explicit rollback, unchanged association, no pending entry in isolated test journal. No latency claim.");
            return 0;
        }
        finally
        {
            Console.CancelKeyPress-=handler;
            if(clean)
            {
                foreach(string file in new[]{"transactions.lock","transactions.next","transactions.json"})
                    File.Delete(Path.Combine(folder.FullName,file));
                folder.Delete();
            }
            else Console.Error.WriteLine("Inspect the isolated journal at "+folder.FullName);
        }
    }
}
