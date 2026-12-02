using QuickClip.Library;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

public sealed class Wave4SettingsTests
{
    [Fact]
    public void MoveSharingProfilePersistsOrderWithoutChangingDefaultAndRollsBackFailure()
    {
        var a=new SharingProfile(Guid.NewGuid(),"A",10);
        var b=new SharingProfile(Guid.NewGuid(),"B",25);
        var c=new SharingProfile(Guid.NewGuid(),"C",50);
        var s=new AppSettings { ShareProfiles=[a,b,c],DefaultShareProfile=b.Id.ToString(),ShareSizeMB=25 };
        Assert.False(SharingProfiles.TryMove(s,b.Id,-1,_=>false));
        Assert.Equal(new[]{a,b,c},SharingProfiles.Get(s));
        Assert.True(SharingProfiles.TryMove(s,c.Id,-1,_=>true));
        var restored=AppSettings.Parse(s.ToJson());
        Assert.Equal(new[]{a,c,b},SharingProfiles.Get(restored));
        Assert.Equal(b,SharingProfiles.Default(restored));
        Assert.Equal(25,restored.ShareSizeMB);
        Assert.False(SharingProfiles.TryMove(restored,a.Id,-1,_=>throw new Exception()));
    }

    [Fact]
    public void RetentionControlRollsBackFailureAndRoundTripsDisableWithoutPurging()
    {
        var s=new AppSettings {TrashRetentionDays=14};
        Assert.False(NativeSettingCommit.TrySet(()=>s.TrashRetentionDays,v=>s.TrashRetentionDays=v,0,()=>false));
        Assert.Equal(14,s.TrashRetentionDays);
        Assert.True(NativeSettingCommit.TrySet(()=>s.TrashRetentionDays,v=>s.TrashRetentionDays=v,0,()=>true));
        Assert.Equal(0,AppSettings.Parse(s.ToJson()).TrashRetentionDays);
        Assert.Null(TrashRetentionPolicy.ExpiresAt(DateTimeOffset.UtcNow,0));
        Assert.Equal(30,AppSettings.Parse(new AppSettings{TrashRetentionDays=30}.ToJson()).TrashRetentionDays);
    }
}
