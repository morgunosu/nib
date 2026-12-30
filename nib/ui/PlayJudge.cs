namespace Nib;

public readonly record struct JumpScore(int Count, int Points, int Misses)
{
    public double Accuracy => Count == 0 ? 0 : Points / (300.0 * Count);
    public JumpScore Add(int grade) => new(Count + 1, Points + Math.Max(0, grade), Misses + (grade < 0 ? 1 : 0));
}

public sealed record JumpAccuracy(JumpScore[] Directions, JumpScore[] Distances);

/// <summary>
/// osu!'s judgement without clicking, fed with the cursor in time order (test ms, osu px): a circle or a slider head
/// counts when the cursor is on it inside its hover window; a slider's ticks, repeats and tail count when the cursor is
/// on the ball, or inside the follow circle (2.4 radii) once it caught it; a spinner counts its turns round the centre.
/// A slider is a 300 with every part, a 100 with half, a 50 with any; a spinner by how much of its turns it got. Runs
/// on one thread (the play window's render thread).
/// </summary>
public sealed class PlayJudge
{
    public const double Follow = 2.4;

    public readonly PlaySet Set;
    public readonly IReadOnlyList<PlayObject> Objects;
    public readonly double Radius;
    /// <summary>Per note: the hover window each side of its time (ms); its state: 0 open, 1 hit, -1 missed; when.</summary>
    public readonly double[] Window;
    public readonly sbyte[] NoteState;
    public readonly double[] NoteAt;
    /// <summary>Per object: 0 open, 300 / 100 / 50, -1 missed; when it was judged.</summary>
    public readonly int[] Result;
    public readonly double[] ResultAt;
    /// <summary>Sliders: the cursor on the ball now, and since when. Spinners: turns so far (radians, signed), turns a minute.</summary>
    public readonly bool[] Tracking;
    public readonly double[] TrackingAt;
    public readonly double[] Spin;
    public readonly double[] Rpm;
    public int N300, N100, N50, Misses, Combo, MaxCombo, Judged;

    private readonly int[] nextEvent, partsHit, objOfNote, early;
    private readonly double[] lastAngle, lastSpinT;
    private int firstNote, firstObject;
    private TrackPoint last;
    private bool any;

    public PlayJudge(PlaySet set)
    {
        Set = set;
        Objects = set.Objects ?? set.Notes.Select((n, i) => new PlayObject
        {
            Kind = ObjectKind.Circle, T = n.T, End = n.T, X = n.X, Y = n.Y, EndX = n.X, EndY = n.Y, Number = n.Number, Color = n.Color, Note = i,
        }).ToList();
        Radius = set.Radius;
        var notes = set.Notes;
        Window = new double[notes.Count];
        for (int i = 0; i < notes.Count; i++)
        {
            // half the gap to the neighbours: a cursor resting on a stack takes one circle at a time
            double before = i > 0 && notes[i - 1].Run == notes[i].Run ? 0.5 * (notes[i].T - notes[i - 1].T) : 150;
            double after = i + 1 < notes.Count && notes[i + 1].Run == notes[i].Run ? 0.5 * (notes[i + 1].T - notes[i].T) : 150;
            Window[i] = Math.Max(1, Math.Min(set.Window, Math.Min(before, after)));
        }
        NoteState = new sbyte[notes.Count];
        NoteAt = new double[notes.Count];
        early = new int[notes.Count];
        objOfNote = new int[notes.Count];
        for (int k = 0; k < Objects.Count; k++)
            if (Objects[k].Note >= 0) objOfNote[Objects[k].Note] = k;
        int n = Objects.Count;
        Result = new int[n];
        ResultAt = new double[n];
        Tracking = new bool[n];
        TrackingAt = new double[n];
        Spin = new double[n];
        Rpm = new double[n];
        nextEvent = new int[n];
        partsHit = new int[n];
        lastAngle = new double[n];
        lastSpinT = new double[n];
        Array.Fill(lastAngle, double.NaN);
    }

    /// <summary>osu!stable's accuracy over what was judged so far.</summary>
    public double Accuracy => Judged == 0 ? 1 : (300.0 * N300 + 100.0 * N100 + 50.0 * N50) / (300.0 * Judged);

    public int ObjectOf(int note) => objOfNote[note];

    // Grade the destination of each scored jump. Misses belong here even when there was no
    // usable landing for the area fit. Slider body grades would measure tracking instead.
    public JumpAccuracy JumpScores()
    {
        var directions = new JumpScore[Snap.Directions];
        var distances = new JumpScore[3];
        for (int i = 1; i < Set.Notes.Count; ++i)
        {
            var a = Set.Notes[i - 1];
            var b = Set.Notes[i];
            int k = objOfNote[i];
            int grade = Result[k];
            if (grade == 0 || Objects[k].Kind != ObjectKind.Circle || !Aim.IsJump(a, b)) continue;
            double dx = b.X - a.X, dy = b.Y - a.Y;
            int direction = Snap.DirIndex(Math.Atan2(dy, dx) * 180 / Math.PI);
            double length = Math.Sqrt(dx * dx + dy * dy);
            int distance = length < 220 ? 0 : length < 300 ? 1 : 2;
            directions[direction] = directions[direction].Add(grade);
            distances[distance] = distances[distance].Add(grade);
        }
        return new JumpAccuracy(directions, distances);
    }

    /// <summary>One cursor sample, test ms and osu px, later than the one before.</summary>
    public void Feed(TrackPoint p)
    {
        if (any && p.T < last.T) return;
        double r = Radius, r2 = r * r;
        var notes = Set.Notes;
        for (int i = firstNote; i < notes.Count; i++)
        {
            var n = notes[i];
            if (n.Follow) continue;
            if (n.T - Window[i] > p.T) break;
            if (NoteState[i] != 0 || p.T > n.T + Window[i]) continue;
            if ((p.X - n.X) * (p.X - n.X) + (p.Y - n.Y) * (p.Y - n.Y) > r2) continue;
            int k = objOfNote[i];
            if (Objects[k].Kind == ObjectKind.Circle)
            {
                // No button press: give an early hover time to improve. A pen already on the
                // target when the 300 window opens should get full credit.
                double error = Math.Abs(p.T - n.T);
                int grade = error <= Set.Window300 ? 300 : error <= Set.Window100 ? 100 : 50;
                if (p.T < n.T && grade < 300)
                {
                    early[i] = grade;
                    continue;
                }
                Circle(i, Math.Max(grade, early[i]), p.T);
            }
            else
            {
                NoteState[i] = 1;
                NoteAt[i] = p.T;
                Hit();
                partsHit[k]++;
            }
        }
        for (int k = firstObject; k < Objects.Count; k++)
        {
            var o = Objects[k];
            if (o.T > p.T) break;
            if (Result[k] != 0) continue;
            if (o.Kind == ObjectKind.Slider) Slider(k, o, p);
            else if (o.Kind == ObjectKind.Spinner) Spinner(k, o, p);
        }
        last = p;
        any = true;
    }

    /// <summary>The clock at <paramref name="now"/>: notes whose window passed are missed, finished sliders and spinners judged.</summary>
    public void Advance(double now)
    {
        var notes = Set.Notes;
        for (int i = firstNote; i < notes.Count; i++)
        {
            var n = notes[i];
            if (n.Follow || NoteState[i] != 0) continue;
            if (early[i] != 0 && now >= n.T)
            {
                Circle(i, early[i], n.T);
                continue;
            }
            if (n.T + Window[i] >= now) break;
            NoteState[i] = -1;
            NoteAt[i] = now;
            Break();
            int k = objOfNote[i];
            if (Objects[k].Kind == ObjectKind.Circle) Score(k, -1, now);
        }
        while (firstNote < notes.Count && (notes[firstNote].Follow || NoteState[firstNote] != 0)) firstNote++;
        // sliders and spinners the cursor gave no sample for since they ended (it rested): judged with where it rests
        for (int k = firstObject; k < Objects.Count; k++)
        {
            var o = Objects[k];
            if (o.T > now) break;
            if (Result[k] != 0 || o.Kind == ObjectKind.Circle || now < o.End + 30) continue;
            var p = any ? last with { T = Math.Max(last.T, o.End + 1) } : new TrackPoint(o.End + 1, 256, 192);
            if (o.Kind == ObjectKind.Slider) Slider(k, o, p);
            else Spinner(k, o, p);
        }
        while (firstObject < Objects.Count && Result[firstObject] != 0) firstObject++;
    }

    private void Circle(int i, int grade, double at)
    {
        NoteState[i] = 1;
        NoteAt[i] = at;
        Hit();
        Score(objOfNote[i], grade, at);
    }

    private void Slider(int k, PlayObject o, TrackPoint p)
    {
        double r = Radius;
        var ev = o.Events;
        while (nextEvent[k] < ev.Length && ev[nextEvent[k]].T <= p.T)
        {
            var e = ev[nextEvent[k]++];
            var (cx, cy) = CursorAt(e.T, p);
            double d = Math.Sqrt((cx - e.X) * (cx - e.X) + (cy - e.Y) * (cy - e.Y));
            if (d <= (Tracking[k] ? Follow * r : r))
            {
                partsHit[k]++;
                Hit();
            }
            else if (e.Kind != SliderEventKind.Tail) Break();  // osu!stable: a missed tail costs points, not the combo
        }
        if (p.T >= o.T)
        {
            var (bx, by) = o.BallAt(p.T);
            double d = Math.Sqrt((p.X - bx) * (p.X - bx) + (p.Y - by) * (p.Y - by));
            bool on = p.T <= o.End && d <= (Tracking[k] ? Follow * r : r);
            if (on != Tracking[k])
            {
                Tracking[k] = on;
                TrackingAt[k] = p.T;
            }
        }
        if (p.T >= o.End && nextEvent[k] >= ev.Length)
        {
            int parts = 1 + ev.Length, got = partsHit[k];
            Score(k, got == parts ? 300 : 2 * got >= parts ? 100 : got > 0 ? 50 : -1, o.End);
            Tracking[k] = false;
            TrackingAt[k] = o.End;
        }
    }

    private void Spinner(int k, PlayObject o, TrackPoint p)
    {
        if (p.T <= o.End)
        {
            double dx = p.X - o.X, dy = p.Y - o.Y;
            if (dx * dx + dy * dy < 100)
                lastAngle[k] = double.NaN;  // too near the centre to read a direction
            else
            {
                double a = Math.Atan2(dy, dx);
                if (!double.IsNaN(lastAngle[k]))
                {
                    double d = a - lastAngle[k];
                    if (d > Math.PI) d -= 2 * Math.PI;
                    else if (d < -Math.PI) d += 2 * Math.PI;
                    Spin[k] += d;
                    double dt = Math.Max(0.5, p.T - lastSpinT[k]), rpm = Math.Abs(d) / dt * 60000 / (2 * Math.PI);
                    Rpm[k] += (rpm - Rpm[k]) * Math.Min(1, dt / 150);
                }
                lastAngle[k] = a;
                lastSpinT[k] = p.T;
            }
            return;
        }
        double got = Math.Abs(Spin[k]) / (2 * Math.PI) / Math.Max(1, o.SpinsNeeded);
        Score(k, got >= 1 ? 300 : got >= 0.9 ? 100 : got >= 0.75 ? 50 : -1, o.End);
        if (got >= 0.75) Hit();
    }

    private (double X, double Y) CursorAt(double t, TrackPoint p)
    {
        if (!any || p.T <= last.T || t >= p.T) return (p.X, p.Y);
        if (t <= last.T) return (last.X, last.Y);
        double f = (t - last.T) / (p.T - last.T);
        return (last.X + (p.X - last.X) * f, last.Y + (p.Y - last.Y) * f);
    }

    private void Score(int k, int result, double at)
    {
        Result[k] = result;
        ResultAt[k] = at;
        Judged++;
        switch (result)
        {
            case 300: N300++; break;
            case 100: N100++; break;
            case 50: N50++; break;
            default:
                Misses++;
                if (Objects[k].Kind != ObjectKind.Circle) Combo = 0;
                break;
        }
    }

    private void Hit()
    {
        Combo++;
        MaxCombo = Math.Max(MaxCombo, Combo);
    }

    private void Break() => Combo = 0;
}
