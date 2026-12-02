namespace QuickClip.NativeUi;
internal sealed record NativeSettingsModel(string Theme,bool Dense,double Scale,string OpenMode,int FrameRate,int[] FrameRates,string OverlapMode,string[] OverlapModes);
internal sealed record NativeGameRow(string Id,string Name,string Provider,string Status,bool CaptureEnabled,bool Ready,string? Detail);
