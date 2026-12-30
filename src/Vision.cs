namespace SpinCounter;

public readonly record struct Area(int X, int Y, int Width, int Height)
{
    public static Area Default => new(150, 15, 340, 330);
    public bool Valid => X >= 0 && Y >= 0 && Width >= 100 && Height >= 100 && X + Width <= 640 && Y + Height <= 360;
}

public static class Vision
{
    public const int Bytes = 640 * 360 * 3, N = 26, Cells = N * N;

    // Block averages, no color labels. Remove the common brightness and
    // soften local edges so small shifts of the chair have less impact.
    public static float[] Describe(byte[] image, Area area)
    {
        Span<float> raw = stackalloc float[Cells];
        float sum = 0;
        for (int j = 0; j < N; j++)
        for (int i = 0; i < N; i++)
        {
            int light = 0, count = 0;
            int x0 = area.X + i * area.Width / N, x1 = area.X + (i+1) * area.Width / N;
            int y0 = area.Y + j * area.Height / N, y1 = area.Y + (j+1) * area.Height / N;
            for (int y = y0; y < y1; y += 2)
            for (int x = x0; x < x1; x += 2)
            {
                int p = (y * 640 + x) * 3;
                light += image[p] + 2 * image[p+1] + image[p+2];
                count++;
            }
            sum += raw[j*N+i] = light / (4f * count);
        }
        var result = new float[Cells];
        float avg = sum / Cells;
        for (int k = 0; k < Cells; k++)
        {
            float v = raw[k];
            if (k >= N && k < Cells-N && k%N != 0 && k%N != N-1)
                v = (4*v + raw[k-1] + raw[k+1] + raw[k-N] + raw[k+N]) / 8;
            result[k] = v - avg;
        }
        return result;
    }
}

public sealed class Profile
{
    readonly float[] weights = new float[Vision.Cells];
    public float[][] Views { get; private set; } = [];
    public double[] Phase { get; private set; } = [];
    public float Scale { get; private set; }

    public float Distance(float[] a, float[] b)
    {
        float total = 0;
        for (int k = 0; k < weights.Length; k++)
            total += weights[k] * MathF.Min(55, MathF.Abs(a[k] - b[k]));
        return total;
    }

    public static Profile Learn(List<float[]> samples)
    {
        if (samples.Count < 32) throw new ArgumentException("Too few frames. Check the connection and try again.");
        var p = new Profile();
        // Ignore the static room, emphasize the regions that change on a turn.
        float sum = 0;
        for (int k = 0; k < Vision.Cells; k++)
        {
            float avg = samples.Average(f => f[k]);
            float sd = MathF.Sqrt(samples.Average(f => (f[k]-avg)*(f[k]-avg)));
            sum += p.weights[k] = Math.Clamp((sd - 3) / 18, 0, 1);
        }
        if (sum < 16) throw new ArgumentException("Too little movement. Draw a tighter frame around yourself and the chair.");
        for (int k = 0; k < Vision.Cells; k++) p.weights[k] /= sum;
        float[] front = new float[Vision.Cells];
        for (int k = 0; k < front.Length; k++)
            front[k] = (samples[0][k] + samples[1][k] + samples[2][k]) / 3;
        float[] diff = samples.Select(v => p.Distance(front,v)).ToArray();
        p.Scale = diff.OrderDescending().Take(5).Average();
        if (p.Scale < 8) throw new ArgumentException("Views look too similar. Include your upper body and the entire chair back.");
        if (diff.TakeLast(5).Average() > p.Scale * .36)
            throw new ArgumentException("Finish facing the camera and hold still.");
        int first = Array.FindIndex(diff, d => d > p.Scale * .17);
        int last = Array.FindLastIndex(diff, d => d > p.Scale * .17);
        if (last-first < 15) throw new ArgumentException("Make one slow turn in about five seconds.");
        var views = new List<float[]> { front };
        // Distance along the observed sequence parameterizes the ring, rather
        // than elapsed time. Pauses during training need no special poses.
        for (int i = first; i <= last; i++)
            if (p.Distance(samples[i],views[^1]) > p.Scale * .055) views.Add(samples[i]);
        if (views.Count < 12) throw new ArgumentException("Too few distinct views. Try turning more slowly.");
        p.Views = views.ToArray();
        p.Phase = new double[views.Count];
        double length = 0;
        for (int i = 1; i <= views.Count; i++)
        {
            length += Math.Min(.42, p.Distance(views[i-1],views[i % views.Count]) / p.Scale);
            if (i < views.Count) p.Phase[i] = length;
        }
        for (int i = 1; i < views.Count; i++) p.Phase[i] /= length;
        var middle = Enumerable.Range(1, views.Count-1).Where(i => p.Phase[i] > .25 && p.Phase[i] < .75);
        if (middle.Any(i => p.Distance(front,views[i]) < p.Scale * .22))
            throw new ArgumentException("Multiple turns detected. Make just one turn.");
        // A sweep out and back repeats the same views in reverse.
        float separation = Enumerable.Range(1, 4).Average(i =>
        {
            int u = Array.FindIndex(p.Phase, x => x >= .08*i);
            int v = Array.FindLastIndex(p.Phase, x => x <= 1 - .08*i);
            return p.Distance(views[u],views[v]);
        });
        if (separation < p.Scale * .27)
            throw new ArgumentException("Sides look too similar. Include the chair back and turn smoothly.");
        return p;
    }
}
