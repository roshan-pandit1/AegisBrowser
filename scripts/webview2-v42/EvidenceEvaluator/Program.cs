using AegisBrowser.V42Evidence;

// Offline interpretation only: this executable never launches or attaches to a browser.
if (args.Length == 3 && args[0] == "--collect")
{
    try { Console.WriteLine(EvidenceCollection.Collect(args[1], args[2])); return 0; }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or
        InvalidOperationException or KeyNotFoundException or FormatException or System.Text.DecoderFallbackException)
    { Console.Error.WriteLine("INCONCLUSIVE: captured observations are incomplete or invalid."); return 2; }
}
if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: EvidenceEvaluator <evidence.json> | --collect <stdout.log> <observer.json>");
    return 2;
}
var result = EvidenceEvaluation.EvaluateFile(args[0]);
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
return result.Status switch { "PASS" => 0, "FAIL" => 1, _ => 2 };
