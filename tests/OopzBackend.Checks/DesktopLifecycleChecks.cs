static class DesktopLifecycleChecks
{
    public static async Task Run()
    {
        var verified = new OopzResult(true, "verified", [], AccountId: "123456");
        var blocked = new OopzResult(false, "blocked by startup overlay", []);
        var attempts = 0;
        var result = await OopzDesktop.IdentifyWithRetry(true,
            _ => Task.FromResult(++attempts < 3 ? blocked : verified), CancellationToken.None);
        Assert(result == verified && attempts == 3, "cold startup retries two blocked attempts");

        attempts = 0;
        await OopzDesktop.IdentifyWithRetry(true, _ => { attempts++; return Task.FromResult(verified); }, CancellationToken.None);
        Assert(attempts == 2, "a newly opened client is checked at least twice");

        attempts = 0;
        await OopzDesktop.IdentifyWithRetry(false, _ => { attempts++; return Task.FromResult(verified); }, CancellationToken.None);
        Assert(attempts == 1, "an existing ready client needs only one check");

        attempts = 0;
        result = await OopzDesktop.IdentifyWithRetry(true, _ => Task.FromResult(++attempts == 1 ? verified : blocked), CancellationToken.None);
        Assert(result == blocked && attempts == 3, "a stale result cannot override a later startup failure");

        var actions = new List<string>();
        await OopzDesktop.StopAndExit(() => { actions.Add("stop"); return Task.FromException(new InvalidOperationException("stop control unavailable")); },
            () => { actions.Add("exit"); return Task.CompletedTask; });
        Assert(actions.SequenceEqual(["stop", "exit"]), "always exit even if the stop control is unavailable");

        try
        {
            await OopzDesktop.StopAndExit(() => Task.FromException(new InvalidOperationException("stop failed")),
                () => Task.FromException(new InvalidOperationException("exit failed")));
            throw new Exception("exit failure was swallowed");
        }
        catch (InvalidOperationException error)
        {
            Assert(error.Message.Contains("stop failed") && error.Message.Contains("exit failed"), "preserve both cleanup failures");
        }
        Console.WriteLine("PASS bounded first-launch identity retries and Oopz exit after sharing");
    }

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
