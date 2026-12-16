using System.Text.Json;

if (args is ["observe", var pid, var library])
{
    try { Observer.Run(int.Parse(pid), library); }
    catch (Exception e)
    {
        Console.Error.WriteLine(e.Message);
        Console.WriteLine("null");
    }
    return;
}
if (args is not ["report", _])
    throw new ArgumentException("observe GAME_PID ABSOLUTE_DLL_PATH | report PACING_CSV < polls.jsonl");

var options = new JsonSerializerOptions { RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true };
var game = Game.Read(args[1]);
var polls = new List<Poll>();
var segments = new List<object>();
var issues = new HashSet<string>();
while (Console.ReadLine() is { } line)
{
    Poll? poll;
    try { poll = JsonSerializer.Deserialize<Poll>(line, options); }
    catch (JsonException) { poll = null; }
    if (poll == null || poll.End < poll.Start || poll.Frames.Any(f => f is null))
    {
        issues.Add(line == "null" ? "observer unavailable" : "invalid telemetry");
        Finish();
        continue;
    }
    if (poll.Start < game.First || poll.End > game.Last) continue;
    if (poll.Focus != game.Pid || poll.Renderer != game.Pid)
    {
        issues.Add("focus or renderer mismatch");
        Finish();
        continue;
    }
    if (poll.Stats.Pid != game.Pid)
    {
        issues.Add("stats PID mismatch");
        Finish();
        continue;
    }
    if (poll.Frames.Length == 0)
    {
        issues.Add("empty timing history");
        Finish();
        continue;
    }
    if (polls.Count > 0)
    {
        var previous = polls[^1];
        string? boundary =
            poll.Stats.ResetSince(previous.Stats) ? "counter reset" :
            poll.Frames[^1].Index < previous.Frames[^1].Index ? "index reset" :
            poll.Start < previous.End || poll.Start - previous.End > game.Frequency / 4 ? "poll discontinuity" :
            poll.Enabled != previous.Enabled || poll.Supported != previous.Supported ? "smoothing state changed" : null;
        if (boundary != null)
        {
            issues.Add(boundary);
            Finish();
        }
    }
    polls.Add(poll);
}
Finish();
if (segments.Count == 0) issues.Add("no attributable timing interval");
Console.WriteLine(JsonSerializer.Serialize(new {
    Status = issues.Count == 0 ? "observed" : "unverified", Issues = issues,
    Game = game, Segments = segments
}));

void Finish()
{
    if (polls.Count == 0) return;
    var baseline = polls.First();
    var final = polls.Last();
    var frames = polls.Skip(1).SelectMany(p => p.Frames)
        .Where(f => f.Index > baseline.Frames.Last().Index)
        .GroupBy(f => f.Index).Select(group => group.Last()).ToArray();
    polls.Clear();
    if (frames.Length == 0)
    {
        issues.Add("no new timings");
        return;
    }
    long missing = final.Frames.Last().Index - (long)baseline.Frames.Last().Index - frames.Length;
    if (missing != 0) issues.Add("missing indices");
    var delta = final.Stats.Since(baseline.Stats);
    bool stale = delta.Submits == 0 || delta.Presents == 0;
    if (stale) issues.Add("stale totals");
    if (baseline.Start - game.First > game.Frequency / 4 || game.Last - final.End > game.Frequency / 4)
        issues.Add("partial window");
    segments.Add(new {
        baseline.Start, final.End, final.Supported, final.Enabled, Missing = missing,
        Observed = frames.Length,
        PresentCounts = frames.All(f => f.Presents.HasValue) ? new {
            Zero = frames.Count(f => f.Presents == 0),
            Once = frames.Count(f => f.Presents == 1),
            Repeated = frames.Count(f => f.Presents > 1),
            ExtraPresents = frames.Sum(f => Math.Max(0L, (long)f.Presents!.Value - 1))
        } : null,
        MotionTriggers = frames.Count(f => (f.Flags & 8) != 0),
        ReprojectionReasons = frames.Count(f => (f.Flags & 3) != 0),
        ThrottledFrames = frames.Sum(f => (f.Flags >> 8) & 15),
        Delta = stale ? null : delta
    });
}

record Frame(uint Index, uint Flags, uint? Presents = null);
record Stats(uint Pid, uint Submits, uint Presents, uint Reprojected, uint Dropped)
{
    public bool ResetSince(Stats start) => Submits < start.Submits || Presents < start.Presents ||
        Reprojected < start.Reprojected || Dropped < start.Dropped;
    public Stats Since(Stats start) => new(Pid, Submits - start.Submits, Presents - start.Presents,
        Reprojected - start.Reprojected, Dropped - start.Dropped);
}
record Poll(long Start, long End, uint Focus, uint Renderer, bool Supported, bool Enabled, Stats Stats, Frame[] Frames);

record Game(uint Pid, long Frequency, long First, long Last, int StereoSubmissions)
{
    public static Game Read(string path)
    {
        var rows = File.ReadLines(path).Skip(1).Select(line => line.Split(',')).ToArray();
        return new(uint.Parse(rows[0][1]), long.Parse(rows[0][2]), long.Parse(rows[0][3]),
            long.Parse(rows[^1][3]), rows.Count(row => row[4] == "1"));
    }
}
