namespace SpinCounter;

public sealed class Counter(Profile profile)
{
    const double CountAt = .90, CenterRange = .043;
    const string CenterHint = "Return to the center and face the camera.";
    public bool WaitingForCenter { get; private set; }
    double position, previousTime = -100, started = -1;
    bool locked;
    int alignX, alignY;
    readonly float[] shifted = new float[Vision.Cells];

    void Translate(float[] sample,int dx,int dy)
    {
        const int n=Vision.N;
        for(int y=0;y<n;y++)
        {
            int row = Math.Clamp(y+dy,0,n-1)*n;
            for(int x=0;x<n;x++) shifted[y*n+x]=sample[row+Math.Clamp(x+dx,0,n-1)];
        }
    }

    // Fit a small translation when the chair faces the camera. Keep the
    // offset fixed through the rest of the lap to preserve shoulder motion.
    void Align(float[] sample)
    {
        var front = profile.Views[0];
        float score = profile.Distance(sample,front);
        alignX = alignY = 0;
        if (score < .16f*profile.Scale) return;
        for (int dy=-2; dy<=2; dy++)
        for (int dx=-2; dx<=2; dx++)
        {
            Translate(sample,dx,dy);
            float cost = profile.Distance(shifted,front)+.036f*profile.Scale*(Math.Abs(dx)+Math.Abs(dy));
            if (cost < score) { score=cost; alignX=dx; alignY=dy; }
        }
    }
    public int Turns { get; private set; }
    public double LastRpm { get; private set; }
    public double Progress => WaitingForCenter ? 1 : Math.Clamp(Math.Abs(position),0,1);
    public string Guidance { get; private set; } = "Face the camera for a moment.";
    bool IsCentered(double offset, double score) =>
        Math.Abs(offset) <= CenterRange && score <= .39 && Math.Abs(alignX)<=1 && Math.Abs(alignY)<=1;

    public void Reacquire()
    {
        position = 0;
        locked = false;
        started = -1;
        Guidance = WaitingForCenter ? CenterHint : "Face the camera for a moment.";
    }

    public bool Feed(double time, float[] sample)
    {
        double elapsed = time - previousTime;
        if (elapsed > .5 || elapsed <= 0) Reacquire();
        if (!locked || Math.Abs(position)<.001) Align(sample);
        if (alignX!=0 || alignY!=0)
        {
            Translate(sample,alignX,alignY);
            sample=shifted;
        }
        int best = -1;
        double score = double.PositiveInfinity, change = 0, nearest = double.PositiveInfinity;
        for (int i = 0; i < profile.Views.Length; i++)
        {
            double distance = profile.Distance(sample, profile.Views[i]) / profile.Scale;
            nearest = Math.Min(nearest, distance);
            // Signed shortest distance around the circular sequence.
            double delta = profile.Phase[i] - position;
            delta -= Math.Round(delta);
            if (locked && Math.Abs(delta) > Math.Clamp(.095 + 1.65 * elapsed, .13, .29)) continue;
            double cost = distance + (locked ? Math.Abs(delta) * .32 : 0);
            if (cost < score) { best = i; score = cost; change = delta; }
        }
        if (best < 0 || score > .55 || score > nearest + .18)
        {
            Guidance = WaitingForCenter ? CenterHint : "Tracking uncertain. Stay in the frame.";
            return false;
        }
        if (!locked)
        {
            if (WaitingForCenter)
            {
                // Require the trained front view close to its original location
                // in the selected frame. A timeout alone must never re-arm it.
                if (!IsCentered(change, score)) return false;
                WaitingForCenter=false;
            }
            if (Math.Abs(change) > .056 || score > .39) return false;
            locked = true;
        }
        previousTime = time;
        double old = position;
        position += change;
        if (Math.Abs(position) < .024) started = -1;
        else if (started < 0 || old * position < 0) started = time - Math.Min(.08,elapsed);
        Guidance = Progress < .045 ? "Ready. Spin in either direction." :
            Progress < .45 ? "Spin detected." :
            Progress < .75 ? "Halfway there." : "Return to your starting position.";
        double travel = Math.Abs(position);
        if (travel + 1e-8 < CountAt) return false;
        // Estimate the full-turn time so the early count doesn't inflate RPM.
        double duration = (time - started) / travel;
        if (duration < .65) { Reacquire(); return false; }
        Turns++;
        LastRpm = 60 / duration;
        // A dropped frame can take us from below 90% straight to center.
        // Only accept that shortcut if the centered image is actually present.
        WaitingForCenter = !IsCentered(travel-1,score);
        Reacquire();
        locked = !WaitingForCenter;
        return true;
    }
}
