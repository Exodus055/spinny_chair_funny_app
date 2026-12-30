namespace SpinCounter;

// Project a rotating seated figure and a chair, without any tracking tags.
public static class Demo
{
    public static void Draw(byte[] data, double angle, int dx=0, int dy=0, int light=0, int lean=0)
    {
        double s = Math.Sin(angle), c = Math.Cos(angle);
        Array.Fill(data,(byte)(36 + light));
        var parts = new List<(double depth, int x, int y, int w, int h, int r, int g, int b, bool oval)>();
        void Shape(int x,int y,int z,int w,int h,int radius,int r,int g,int b,bool oval=true)
        {
            double depth = z*c - x*s;
            double width = Math.Sqrt(w*w*c*c + radius*radius*s*s);
            parts.Add((depth,320+dx+(int)(x*c+z*s),y+dy,(int)width,h,r,g,b,oval));
        }
        Shape(0,294,0,9,38,9,91,102,113,false);
        Shape(0,324,0,94,5,94,83,98,112);
        Shape(0,244,0,90,13,91,74,89,108,false);
        for (int i = -1; i <= 1; i+=2)
        {
            Shape(i*31,225,42,29,17,66,100,122,151);
            Shape(i*31,267,98,19,44,18,87,105,131);
            Shape(i*31,311,111,20,10,30,165,180,191);
            Shape(i*77,211,4,6,30,7,93,106,120,false);
            Shape(i*77,184,4,12,6,43,123,136,150,false);
        }
        Shape(0,147,-57,76,88,14,66,78,101,false);
        Shape(0,63,-57,76,21,14,66,78,101);
        Shape(0,154,-70,24,64,5,49,60,78,false);
        Shape(lean,164,1,63,70,37,48,156,142);
        for(int i=-1;i<=1;i+=2)
            Shape(i*53+lean,156,5,16,42,21,62,177,160);
        Shape(lean,102,6,15,20,16,201,146,109);
        Shape(lean,70,7,32,38,32,227,178,136);
        Shape(lean,50,5,34,21,34,95,71,65);
        Shape(lean,68,-13,31,34,18,95,71,65);
        if(c>0) for(int i=-1;i<=1;i+=2) Shape(lean+i*12,74,37,3,4,3,57,51,50);
        foreach (var t in parts.OrderBy(t=>t.depth))
        {
            for(int y=Math.Max(0,t.y-t.h); y<=Math.Min(359,t.y+t.h);y++)
            {
                double d = (double)(y-t.y)/t.h;
                int half = t.oval ? (int)(t.w*Math.Sqrt(1-d*d)) : t.w;
                for(int x=Math.Max(0,t.x-half);x<=Math.Min(639,t.x+half);x++)
                {
                    int p=3*(y*640+x);
                    data[p]=(byte)Math.Clamp(t.b+light,0,255);
                    data[p+1]=(byte)Math.Clamp(t.g+light,0,255);
                    data[p+2]=(byte)Math.Clamp(t.r+light,0,255);
                }
            }
        }
    }

    public static Profile Train()
    {
        var data=new byte[Vision.Bytes];
        var frames=new List<float[]>();
        for(int i=-14;i<100;i++)
        {
            Draw(data, Math.Clamp(i / 78d,0,1)*Math.Tau);
            frames.Add(Vision.Describe(data,Area.Default));
        }
        return Profile.Learn(frames);
    }
}
