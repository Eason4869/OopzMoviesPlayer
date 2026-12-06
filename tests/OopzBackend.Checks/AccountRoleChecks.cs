using System.Text.Json;

static class AccountRoleChecks
{
    public static void Run()
    {
        var old = JsonSerializer.Deserialize<AppSettings>("{\"Account\":\"old-presenter\"}")!;
        if (old.BroadcastAccount != "old-presenter") throw new Exception("Old account must migrate to B");
        foreach (var json in new[] { "{\"Account\":\"legacy\",\"BroadcastAccount\":\"B\"}", "{\"BroadcastAccount\":\"B\",\"Account\":\"legacy\"}" })
            if (JsonSerializer.Deserialize<AppSettings>(json)!.BroadcastAccount != "B") throw new Exception("Explicit B must win over legacy field");
        var serialized = JsonSerializer.Serialize(old);
        if (serialized.Contains("\"Account\":")) throw new Exception("Legacy field must not be written");
        if (new AppSettings().BroadcastAccount != "") throw new Exception("New installs must have no preset B");
        Console.WriteLine("PASS separate B configuration, legacy migration, clean defaults");
    }
}
