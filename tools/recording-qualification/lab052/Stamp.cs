using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Diagnostics;
using System.Media;
using System.Runtime.InteropServices;
class Pulse:Form{
 [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [STAThread] static void Main(){SetProcessDPIAware();Application.Run(new Pulse());}
 int tick,phase,typed; string mode="motion"; SoundPlayer sound; bool lab;

 Stopwatch clock=Stopwatch.StartNew();
 bool hidden;
 protected override void OnResize(EventArgs e){
  base.OnResize(e);if(clock==null)return;
  bool x=WindowState==FormWindowState.Minimized;
  if(x!=hidden){hidden=x;File.AppendAllText("windows.log",clock.ElapsedMilliseconds+" "+(x?"min":"show")+Environment.NewLine);}
 }
 Pulse(){
 lab=Environment.GetCommandLineArgs().Length>1;
 Text="Muninn Lab   /   Pulse"; ClientSize=new Size(640,360); FormBorderStyle=FormBorderStyle.FixedSingle; MaximizeBox=false;DoubleBuffered=true;
 BackColor=Color.FromArgb(15,24,43);StartPosition=FormStartPosition.CenterScreen;
 KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Escape)Close();if(e.KeyCode==Keys.Space)mode=mode=="still"?"motion":"still";};
 var t=new Timer{Interval=33};
 Shown+=(s,e)=>{
 if(lab){uint pid;var tid=GetWindowThreadProcessId(Handle,out pid);
 File.WriteAllText("target.txt",string.Join("|",Handle,tid,pid,Process.GetCurrentProcess().StartTime.ToFileTimeUtc(),Screen.FromControl(this).DeviceName));
 sound=new SoundPlayer("tone.wav");sound.PlayLooping();}
 t.Start();};
 t.Tick+=(s,e)=>{
 if(lab){try{string m=File.ReadAllText("mode.txt").Trim();if(m!=mode){mode=m;if(mode=="exit"){Close();return;} WindowState=mode=="min"?FormWindowState.Minimized:FormWindowState.Normal;}}catch(IOException){}}
 if(mode=="motion"){tick++;Invalidate();}else if(mode=="typing"&&++phase%5==0){typed++;Invalidate(new Rectangle(0,285,640,60));}};
 }
 protected override void OnPaint(PaintEventArgs e){

 int tm=(int)clock.ElapsedMilliseconds;
 if(!hidden)File.AppendAllText("paints.log",tm+Environment.NewLine);
 var g=e.Graphics;
 for(int j=0;j<20;++j)g.FillRectangle((tm&(1<<j))!=0?Brushes.White:Brushes.Black,20+j*30,182,26,24);
 using(var big=new Font("Consolas",20,FontStyle.Bold))using(var small=new Font("Consolas",11)){
 g.DrawString("PULSE   /   01",big,Brushes.White,24,22);
 g.DrawString("SPACE pause    ESC exit",small,Brushes.LightSteelBlue,375,33);
 for(int i=0;i<12;i++)g.FillRectangle(Brushes.DarkSlateBlue,30+49*i,95,41,6);
 g.FillEllipse(Brushes.Turquoise,30+Math.Abs(tick*6%1080-540),132,40,40);
 g.DrawString("FRAME "+tick.ToString("00000"),big,Brushes.Gold,24,215);
 g.DrawString("INPUT  >  "+new string('X',typed%36),small,Brushes.White,26,300);
 }}
}
