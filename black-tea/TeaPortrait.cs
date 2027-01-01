// BLACK-TEA | GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace BlackTea;

// A short-arc portrait. Cross sections follow the original artwork in texels.
// Each solid has its own local depth and surface normals, including the
// front of the glasses, cup and fingers. The skyline stays fixed in world space.
internal sealed class TeaPortrait : Grid
{
    readonly AxisAngleRotation3D yaw=new(new Vector3D(0,1,0),0);
    readonly AxisAngleRotation3D nod=new(new Vector3D(1,0,0),0);
    readonly AxisAngleRotation3D wrist=new(new Vector3D(0,0,1),0);
    readonly SolidColorBrush sun=new(Color.FromRgb(237,29,44));
    readonly Viewport3D scene=new(){IsHitTestVisible=false,ClipToBounds=true};
    readonly Model3DGroup subject=new(),hand=new();
    readonly Model3DGroup head=new();
    static readonly Lazy<Material> pigment=new(() => {
        var bitmap=new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption=BitmapCacheOption.OnLoad;
        bitmap.UriSource=new Uri("pack://application:,,,/BLACK-TEA;component/RedTea.png");
        bitmap.EndInit();
        bitmap.Freeze();
        var surface=new DiffuseMaterial(new ImageBrush(bitmap){Stretch=Stretch.Fill,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,1,1)});
        surface.Freeze();
        return surface;
    });
    Point start;
    double manualYaw,manualNod,x0,y0,lean,lift;
    public double Angle=>yaw.Angle;
    public double Pitch=>nod.Angle;
    public double GlassAngle=>wrist.Angle;
    public int Vertices {get;private set;}
    // Stick to the local 3D joints. The software renderer should do no
    // animation work while the launcher is inactive or the game is running.
    readonly System.Windows.Threading.DispatcherTimer drift = new(
        System.Windows.Threading.DispatcherPriority.Background) { Interval=TimeSpan.FromMilliseconds(42) };
    readonly System.Diagnostics.Stopwatch idleTime=new();
    double restUntil;
    internal bool IsDrifting=>drift.IsEnabled;
    internal void AllowMotion(bool visible)
    {
        if(visible && SystemParameters.ClientAreaAnimation) {
            if(drift.IsEnabled)return;
            idleTime.Start();
            drift.Start();
        } else {
            drift.Stop();
            idleTime.Stop();
        }
    }

    void TickDrift(object? sender,EventArgs args)
    {
        if(!SystemParameters.ClientAreaAnimation){AllowMotion(false);return;}
        if(IsMouseCaptured)return;
        double seconds=idleTime.Elapsed.TotalSeconds-restUntil;
        if(seconds>0)Pose(seconds);
    }

    internal void Pose(double seconds)
    {
        // One turn every 16 seconds. Blend out near the manual limits.
        double phase=seconds*Math.Tau/16;
        double weight=Math.Clamp(seconds/1.2,0,1);
        double turn=4.2*Math.Sin(phase)*weight;
        double breath=.85*Math.Sin(2*phase)*weight;
        yaw.Angle=manualYaw+turn*(1-Math.Abs(manualYaw)/11);
        nod.Angle=manualNod+lean+breath*(1-Math.Abs(manualNod)/5);
        wrist.Angle=lift-.075*yaw.Angle+.65*weight*Math.Sin(2*phase-.35);
    }

    readonly TranslateTransform skylineOffset=new();
    internal void Follow(double x,double y)
    {
        x=Math.Clamp(x,-1,1);
        y=Math.Clamp(y,-1,1);
        yaw.Angle=8*x;
        nod.Angle=4*y;
        wrist.Angle=-2*x-2*y;
        skylineOffset.X=-11*x;
        skylineOffset.Y=-5*y;
    }

    public TeaPortrait()
    {
        drift.Tick+=TickDrift;
        Unloaded+=(_,_)=>AllowMotion(false);
        Background=Brushes.Transparent;
        Focusable=true;
        Cursor=Cursors.Hand;
        ClipToBounds=true;
        ToolTip="Drag to turn • Arrow keys to tilt • Double-click or Home to reset";
        System.Windows.Automation.AutomationProperties.SetName(this,"Interactive 3D portrait. Arrow keys rotate. Home resets.");
        Children.Add(new Skyline(sun){IsHitTestVisible=false,RenderTransform=skylineOffset,Margin=new Thickness(-13,-7,-13,-7)});
        scene.Camera=new OrthographicCamera(new Point3D(772,-415,3000),new Vector3D(0,0,-1),new Vector3D(0,1,0),1680){NearPlaneDistance=1,FarPlaneDistance=4500};
        var world=new Model3DGroup();
        world.Children.Add(new AmbientLight(Color.FromRgb(215,204,205)));
        world.Children.Add(new DirectionalLight(Color.FromRgb(71,73,71),new Vector3D(-.28,-.45,-1)));
        world.Children.Add(new DirectionalLight(Color.FromRgb(126,21,24),new Vector3D(.8,-.4,.15)));
        subject.Transform=new RotateTransform3D(yaw,new Point3D(742,-426,30));
        head.Transform=new RotateTransform3D(nod,new Point3D(704,-390,40));
        hand.Transform=new RotateTransform3D(wrist,new Point3D(1240,-661,100));

        // Shoulders and neck
        Solid(subject,(381,588,770,-40,72),(442,578,802,-46,112),(497,562,804,-42,118),
            (523,548,848,-32,122),(560,474,975,-25,146),(607,310,1063,-19,153),
            (648,230,1114,-22,160),(714,183,1146,-34,181),(777,164,1180,-38,187),(845,180,1180,-72,145));
        // Back of cap, then skull and jaw
        Solid(head,(228,604,698,-145,30),(274,564,712,-145,38),(343,509,719,-153,44),
            (387,490,697,-157,49),(420,514,649,-161,38),(435,569,603,-162,19));
        Solid(head,(91,727,785,-8,39),(101,681,803,-10,78),(125,638,842,-9,121),
            (157,601,860,-9,151),(196,579,873,-8,158),(224,575,878,-7,155),
            (254,566,867,0,151),(291,582,867,4,162),(322,604,867,12,152),
            (352,624,852,18,139),(383,637,846,30,120),(411,667,846,43,99),
            (434,713,835,41,71),(446,749,799,42,38));
        Solid(head,(238,597,606,102,4),(248,584,621,101,12),(277,580,630,102,20),
            (310,597,628,101,15),(325,610,625,101,8));
        // A defined bridge and nose keep the profile legible off-axis.
        Solid(head,(235,818,842,121,12),(257,817,847,130,25),(291,801,860,139,49),
            (303,805,856,142,40),(316,829,847,135,18));
        Solid(head,(199,741,753,152,5),(214,742,799,153,16),(228,744,831,153,23),
            (253,748,822,153,24),(270,761,811,154,15),(280,785,801,150,8));
        Solid(head,(236,848,860,114,10),(250,850,895,112,30),(262,852,912,107,38),
            (276,855,907,108,32),(303,862,895,106,23),(313,883,891,105,6));
        // Forearm, palm and tulip-shaped glass
        Solid(hand,(387,1172,1215,39,20),(415,1166,1247,41,36),(465,1120,1283,44,55),
            (501,1096,1302,52,68),(533,1117,1300,52,87),(590,1144,1299,60,79),
            (646,1185,1294,61,65),(696,1194,1314,58,66),(777,1186,1343,46,87),(818,1187,1345,39,91));
        Solid(hand,(262,1086,1121,146,17),(267,1052,1151,146,48),(280,1028,1173,146,72),
            (310,1042,1159,146,60),(346,1048,1152,146,52),(372,1044,1156,146,57),
            (418,1027,1170,146,73),(441,1033,1164,146,66),(458,1047,1149,146,54),
            (468,1056,1144,146,42),(472,1083,1128,146,18));
        Solid(hand,(382,1182,1198,198,10),(393,1141,1235,196,29),(404,1143,1244,197,35),
            (421,1160,1255,189,22),(427,1213,1255,173,10));
        Solid(hand,(425,1200,1216,196,8),(452,1155,1262,198,24),(474,1137,1186,208,19),
            (492,1117,1147,209,14),(499,1129,1138,207,6));
        // A narrow tapered solid for the steam above the rim.
        Solid(hand,(86,1133,1140,112,2),(119,1098,1116,112,7),(145,1088,1108,113,9),
            (192,1111,1128,109,9),(220,1103,1120,109,7),(253,1079,1091,112,5),(261,1080,1084,110,2));
        subject.Children.Add(head);
        subject.Children.Add(hand);
        world.Children.Add(subject);
        scene.Children.Add(new ModelVisual3D {Content=world});
        Children.Add(scene);
    }

    internal void HomeView()
    {
        Focusable=false;
        ToolTip=null;
        System.Windows.Automation.AutomationProperties.SetName(this,"BLACK-TEA");
        scene.Camera=new OrthographicCamera(new Point3D(817,-402,3000),new Vector3D(0,0,-1),new Vector3D(0,1,0),1180){NearPlaneDistance=1,FarPlaneDistance=4500};
    }

    void Solid(Model3DGroup parent,params (double y,double l,double r,double z,double depth)[] bands)
    {
        const int steps=24;
        var mesh=new MeshGeometry3D();
        for(int i=0;i<bands.Length;i++){
            var (y,l,r,z,depth)=bands[i];
            for(int j=0;j<steps;j++){
                double a=(j-steps/4)*2*Math.PI/steps;
                double x=(l+r+(r-l)*Math.Sin(a))*.5;
                mesh.Positions.Add(new Point3D(x,-y,z+Math.Cos(a)*depth));
                mesh.TextureCoordinates.Add(new Point(x/2048,Math.Min(y,777)/778));
                if(i==0)continue;
                int b=i*steps+j, c=i*steps+(j+1)%steps;
                foreach(int v in new[]{b-steps,b,c,c,c-steps,b-steps})mesh.TriangleIndices.Add(v);
            }
        }
        int last=(bands.Length-1)*steps;
        for(int j=1;j<steps-1;j++){
            foreach(int v in new[]{0,j,j+1,last,last+j+1,last+j})mesh.TriangleIndices.Add(v);
        }
        Vertices+=mesh.Positions.Count;
        mesh.Freeze();
        Material paint=pigment.Value;
        if(parent==hand && bands[0].y==86)
            paint=new EmissiveMaterial(new SolidColorBrush(Color.FromArgb(98,255,190,166)));
        var solid=new GeometryModel3D(mesh,paint);
        solid.Freeze();
        parent.Children.Add(solid);
    }

    internal void Meter(int capacity,int? used)
    {
        double pressure=capacity>0 && used.HasValue ? Math.Clamp((double)used.Value/capacity,0,1) : 0;
        double heat=Math.Clamp((pressure-.65)/.30,0,1);
        // Capacity sets the resting stance. With live data the glass rises
        // as headroom shrinks. Keep the current idle phase across samples.
        double tier=capacity>0?Math.Clamp((capacity-8192)/16384.0,-.25,1):0;
        lean=2*tier-4*heat;
        lift=2*tier+6*heat;
        sun.Color=Color.FromRgb(247,(byte)(36+87*heat),(byte)(46-16*heat));
        Pose(IsMouseCaptured ? 0 : Math.Max(0,idleTime.Elapsed.TotalSeconds-restUntil));
    }
    internal void Rotate(double x,double y)
    {
        manualYaw=Math.Clamp(x,-11,11);
        manualNod=Math.Clamp(y,-5,5);
        restUntil=idleTime.Elapsed.TotalSeconds+4.0;
        Pose(0);
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if(e.ClickCount==2){Rotate(0,0);ReleaseMouseCapture();return;}
        Rotate(yaw.Angle,nod.Angle-lean);
        start=e.GetPosition(this);x0=manualYaw;y0=manualNod;
        CaptureMouse();e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(!IsMouseCaptured)return;
        if(e.LeftButton!=MouseButtonState.Pressed){ReleaseMouseCapture();return;}
        var p=e.GetPosition(this);
        Rotate(x0+(p.X-start.X)*.16,y0+(p.Y-start.Y)*.12);
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){base.OnMouseLeftButtonUp(e);ReleaseMouseCapture();}
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        restUntil=idleTime.Elapsed.TotalSeconds+4.0;
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch(e.Key){
            case Key.Left: Rotate(manualYaw-4,manualNod); break;
            case Key.Right: Rotate(manualYaw+4,manualNod); break;
            case Key.Up: Rotate(manualYaw,manualNod-2); break;
            case Key.Down: Rotate(manualYaw,manualNod+2); break;
            case Key.Home: Rotate(0,0); break;
            default:return;
        }
        e.Handled=true;
    }

    sealed class Skyline(SolidColorBrush sun) : FrameworkElement
    {
        static SolidColorBrush Ink(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
        protected override void OnRender(DrawingContext dc)
        {
            dc.PushTransform(new ScaleTransform(ActualWidth/470,ActualHeight/202));
            dc.DrawRectangle(new RadialGradientBrush(Color.FromRgb(87,13,22),Color.FromRgb(9,6,9)){Center=new(.43,.48),GradientOrigin=new(.43,.48),RadiusY=.8,RadiusX=.56},null,new Rect(0,0,470,202));
            var ry=Math.Min(105,105*ActualWidth*202/(470*Math.Max(1,ActualHeight)));
            dc.DrawEllipse(sun,null,new Point(211,ry<90?88:111),105,ry);
            var night=Ink("#0B070A");
            for(int j=0;j<9;j++)
                dc.DrawRectangle(night,null,new Rect(0,118+j*9,470,1+j*.82));
            var random=new Random(77);
            for(int j=0;j<47;j++){
                double x=random.Next(2,418),h=random.Next(12,65);
                dc.DrawRectangle(night,null,new Rect(x,204-h,random.Next(3,14),h));
            }
            Palm(dc,night,80,61,1);
            Palm(dc,night,114,123,.54);
            Palm(dc,night,400,93,.7);
            dc.Pop();
        }
        static void Palm(DrawingContext dc,Brush ink,double x,double y,double scale)
        {
            dc.PushTransform(new TranslateTransform(x,y));
            dc.PushTransform(new ScaleTransform(scale,scale));
            dc.DrawGeometry(ink,null,Geometry.Parse("M-5,0 Q-8,43 -55,172 L-37,172 Q-6,64 3,0Z"));
            foreach(double angle in new[]{-154d,-126,-82,-36,3,36,70,115,148}){
                dc.PushTransform(new RotateTransform(angle));
                dc.DrawGeometry(ink,null,Geometry.Parse("M-4,0 Q34,-27 72,8 L47,0 51,5 38,-1 40,3 30,-1 32,2 24,0 27,3 14,1 21,5 8,3Z"));
                dc.Pop();
            }
            dc.Pop();dc.Pop();
        }
    }
}
