using System.Text.Json;
using DSC.TLink.DLSProNet;
using NeoHub.Services.Settings;
using Xunit;

namespace NeoHub.Tests;

public class DlsProfileTests : ISettingsPersistenceService, IDisposable
{
    public string PersistPath { get; } = Directory.CreateTempSubdirectory("neohub-test-").FullName;
    object ISettingsPersistenceService.GetSettings(Type type)=>throw new NotSupportedException();
    Task ISettingsPersistenceService.SaveSettingsAsync(Type type,object settings)=>throw new NotSupportedException();
    public void Dispose()=>Directory.Delete(PersistPath,true);
    private const string Id="ABCDEF000001";

    [Fact]
    public void SavedProfileReopensOnlyForMatchingIntegration()
    {
        var service=new DlsProfiles(this);
        var profile=service.Save(Id,null,"192.0.2.10",3062,null,DlsMode.HS3128,"A4B5","918273");
        var path=Path.Combine(PersistPath,"profile.json");
        File.WriteAllText(path,JsonSerializer.Serialize(profile));
        var json=File.ReadAllText(path);
        Assert.DoesNotContain("918273",json);
        Assert.DoesNotContain("\"A4B5\"",json);
        var saved=JsonSerializer.Deserialize<DlsProfile>(json)!;
        var reopened=new DlsProfiles(this);
        var settings=reopened.Open(Id.ToLowerInvariant(),saved);
        Assert.Equal(Id,settings.PanelId,ignoreCase:true);
        Assert.Equal("A4B5",settings.Account);
        Assert.Equal("918273",settings.AccessCode);
        Assert.Throws<InvalidOperationException>(()=>reopened.Open("ABCDEF000002",saved));
        var edited=reopened.Save(Id,saved,"192.0.2.11",3099,"000000000001",DlsMode.ProNet,"","123456");
        var result=reopened.Open(Id,edited);
        Assert.Equal("000000000001",result.PanelId);
        Assert.Equal("A4B5",result.Account);
        Assert.Equal("123456",result.AccessCode);
        Assert.Equal(3099,result.Port);
        Assert.Equal(DlsMode.ProNet,result.Mode);
        saved.ProtectedCredentials="invalid";
        Assert.Throws<InvalidOperationException>(()=>reopened.Open(Id,saved));
    }

    [Theory]
    [InlineData("bad",3062,"AABB","112233")]
    [InlineData("192.0.2.1",0,"AABB","112233")]
    [InlineData("192.0.2.1",3062,"XYZ1","112233")]
    [InlineData("192.0.2.1",3062,"AABB","")]
    public void InvalidProfile(string host,int port,string account,string code) =>
        Assert.Throws<ArgumentException>(()=>new DlsProfiles(this).Save(Id,null,host,port,null,DlsMode.HS3128,account,code));
}
