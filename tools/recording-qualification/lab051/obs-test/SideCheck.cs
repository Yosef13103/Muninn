using System;
using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using P=System.IntPtr;
class DX:Form {
 protected override bool ShowWithoutActivation {get{return true;}}
 [DllImport("user32.dll")] static extern bool ShowWindow(P h,int cmd);

 [StructLayout(LayoutKind.Sequential)] struct Desc {public uint width,height,num,den,format,scan,scale,samples,quality,usage,buffers; public P window; public int windowed,effect,flags;}
 [DllImport("d3d11.dll")] static extern int D3D11CreateDeviceAndSwapChain(P adapter,int type,P software,int flags,P levels,int count,int sdk,ref Desc desc,out P chain,out P device,out int level,out P context);
 [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(P hwnd,out uint pid);
 delegate int GetBuffer(P chain,int index,ref Guid id,out P buf);
 delegate int CreateView(P device,P buf,P desc,out P view);
 delegate void Clear(P context,P view,float[] rgba);
 delegate int Present(P chain,int sync,int flags);
 Delegate Method(P obj,int index,Type t){return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),index*P.Size),t);}
 [STAThread] static void Main(){SetProcessDPIAware();Application.Run(new DX());}
 public DX(){
 Text="Pulse / Direct3D 11";ClientSize=new Size(640,360);StartPosition=FormStartPosition.Manual;
 Screen s2=Array.Find(Screen.AllScreens,x=>!x.Primary && x.DeviceName.EndsWith("DISPLAY2"));
 if(s2==null)throw new Exception("Secondary required");
 Location=new Point(s2.WorkingArea.Left+90,s2.WorkingArea.Top+90);
 FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
 KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Escape)Close();};
 bool lab=Environment.GetCommandLineArgs().Length>1;
 Shown+=(s,e)=>{
 P chain,device,context,buf,view;int level;
 Desc d=new Desc{width=640,height=360,den=1,format=28,samples=1,usage=32,buffers=2,window=Handle,windowed=1,effect=4};
 Marshal.ThrowExceptionForHR(D3D11CreateDeviceAndSwapChain(P.Zero,1,P.Zero,0,P.Zero,0,7,ref d,out chain,out device,out level,out context));
 Guid id=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
 Marshal.ThrowExceptionForHR(((GetBuffer)Method(chain,9,typeof(GetBuffer)))(chain,0,ref id,out buf));
 Marshal.ThrowExceptionForHR(((CreateView)Method(device,9,typeof(CreateView)))(device,buf,P.Zero,out view));
 var clear=(Clear)Method(context,50,typeof(Clear));var present=(Present)Method(chain,8,typeof(Present));
 uint pid;uint tid=GetWindowThreadProcessId(Handle,out pid);
 if(lab)File.WriteAllText("target.txt",string.Join("|",Handle,tid,pid,Process.GetCurrentProcess().StartTime.ToFileTimeUtc(),Screen.FromControl(this).DeviceName));
 var clock=Stopwatch.StartNew();int n=0;string last="";
 var timer=new Timer{Interval=16};
 timer.Tick+=(sender,args)=>{
 if(lab){try{string mode=File.ReadAllText("mode.txt").Trim();if(last!=mode){
 if(mode=="exit"){Close();return;}
 if(mode=="min")ShowWindow(Handle,7);else if(WindowState==FormWindowState.Minimized){
 ShowWindow(Handle,4);
 if(File.Exists(@"..\park.test")){
 var prev=Location;Location=new Point(-32000,-32000);System.Threading.Thread.Sleep(16);Location=prev;}}
 if(WindowState!=FormWindowState.Minimized&&Screen.FromHandle(Handle).Primary){Close();return;}
 File.AppendAllText("present.log",DateTime.Now.ToString("HH:mm:ss.fff")+" "+WindowState+" frames="+n+" level="+level.ToString("x")+"\n");last=mode;
 }}catch(IOException){}}
 if(WindowState!=FormWindowState.Minimized){
 clear(context,view,new float[]{.09f,(float)(.37+.24*Math.Sin(clock.Elapsed.TotalSeconds*2)),.58f,1});
 Marshal.ThrowExceptionForHR(present(chain,1,0));n++;}
 if(lab&&clock.Elapsed.TotalSeconds>90)Close();
 };timer.Start();};
 }
}
