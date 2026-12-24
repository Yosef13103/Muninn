using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
class Churn {
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex,string cls,string title,uint style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr module,IntPtr context);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetWindowText(IntPtr hwnd,string text);
 [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
 [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
 static int Main(string[] args) {
  SetProcessDPIAware();
  string target="Pulse / Direct3D 11", other=new string('z',target.Length);
  string longer=target+" additional caption";
  int x=args[0]=="side"?-1800:80;
  var watch=Stopwatch.StartNew();
  var windows=new IntPtr[12];
  for(int i=0;i<windows.Length;i++){
   windows[i]=CreateWindowEx(0x08000080,"STATIC",other,0x00C00000,x,450,50,50,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
   if(windows[i]==IntPtr.Zero||IsWindowVisible(windows[i]))return 1;
  }
  int n=0;
  try {
    if(args[1]=="duplicate"){SetWindowText(windows[0],target);Thread.Sleep(2300);return 0;}
    while(watch.ElapsedMilliseconds<3700 && n<320000) {
     foreach(var w in windows) {
      if(!SetWindowText(w,other)||!SetWindowText(w,longer))return 2;
      n++;
     }
     if(n%3000==0)Thread.Sleep(1);
    }
    Console.WriteLine("{0} pairs, {1}ms",n,watch.ElapsedMilliseconds);
  }finally{foreach(var w in windows)DestroyWindow(w);}
  return 0;
 }
}
