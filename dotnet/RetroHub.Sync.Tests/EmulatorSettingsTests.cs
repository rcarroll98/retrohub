using RetroHub.Sync;
namespace RetroHub.Sync.Tests;
public class EmulatorSettingsTests
{
    [Fact] public void ValuesRejectInvalidNumbersAndLineInjection()
    {
        var setting=new EmulatorSetting { Key="Graphics/scale",Type="int",Minimum=1,Maximum=4 };
        Assert.Equal("2",setting.Validate("2"));
        Assert.Throws<ArgumentException>(()=>setting.Validate("5"));
        Assert.Throws<ArgumentException>(()=>setting.Validate("2\nOther=true"));
        Assert.Throws<ArgumentException>(()=>new EmulatorSetting { Type="float" }.Validate("NaN"));
        Assert.Throws<InvalidOperationException>(()=>new EmulatorSetting { ReadOnly="Host owned" }.Validate("anything"));
    }
    [Fact] public void NativeChoicesUseSerializedValues()
    {
        var setting=new EmulatorSetting {Type="string",Choices=["Automatic","Vulkan"],ChoiceValues=["auto","vulkan"]};
        Assert.Equal("Vulkan",setting.Display("vulkan"));Assert.Equal("vulkan",setting.Validate("vulkan"));
        Assert.Throws<ArgumentException>(()=>setting.Validate("Vulkan"));
    }
    [Fact] public void DeviceDefaultsAndGameOverridesResetIndependently()
    {
        using var catalog=Catalog.Open(":memory:","settings-test","Settings test");
        var setting=new EmulatorSetting {Key="Graphics/scale",Type="int",DefaultValue="1",Minimum=1,Maximum=4};
        EmulatorSettings.Save(catalog,EmulatorEngine.Dolphin,null,setting,"2");
        EmulatorSettings.Save(catalog,EmulatorEngine.Dolphin,"game",setting,"3");
        Assert.Equal("3",EmulatorSettings.Effective(catalog,EmulatorEngine.Dolphin,"game",setting));
        Assert.Equal("2",EmulatorSettings.Effective(catalog,EmulatorEngine.Dolphin,"other",setting));
        EmulatorSettings.Reset(catalog,EmulatorEngine.Dolphin,"game");
        Assert.Equal("2",EmulatorSettings.Effective(catalog,EmulatorEngine.Dolphin,"game",setting));
        EmulatorSettings.Reset(catalog,EmulatorEngine.Dolphin,null);
        Assert.Equal("1",EmulatorSettings.Effective(catalog,EmulatorEngine.Dolphin,"game",setting));
    }
    [Fact] public void StagedNativeSchemasHaveValidDefaults()
    {
        if(!OperatingSystem.IsWindows())return;
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null&&!Directory.Exists(Path.Combine(root.FullName,"native","src")))root=root.Parent;
        if(root is null)return;
        string path=Path.Combine(root.FullName,"dotnet","RetroHub.App","Platforms","Windows","libs","x64");
        EmulatorSession.ConfigureNativeDirectory(path);
        var errors=new List<string>();
        string directory=Path.Combine(Path.GetTempPath(),"retrohub-settings-"+Guid.NewGuid().ToString("N"));
        using var catalog=Catalog.Open(":memory:","native-test","Native test");
        foreach(var engine in new[]{EmulatorEngine.Dolphin,EmulatorEngine.Pcsx2,EmulatorEngine.Ppsspp,EmulatorEngine.Xbox})
        {
            var schema=EmulatorSettings.Schema(engine);Assert.True(schema.Count>50);
            if(engine==EmulatorEngine.Ppsspp)
                foreach(string key in new[]{"Graphics/GraphicsBackend","Graphics/SoftwareRenderer","Graphics/MultiThreading"})
                    Assert.NotEmpty(schema.Single(r=>r.Key==key).ReadOnly);
            foreach(var setting in schema.Where(s=>s.ReadOnly.Length==0))
            {
                try {setting.Validate(setting.DefaultValue);}
                catch(Exception ex){errors.Add(engine+" "+setting.Key+" default '"+setting.DefaultValue+"': "+ex.Message);}
            }
            if(engine!=EmulatorEngine.Xbox)catalog.SetMetadataValue("graphics-resolution-test","2");
            Assert.Null(EmulatorSettings.Prepare(catalog, engine, "test", directory));
            if(engine!=EmulatorEngine.Xbox)Assert.Equal("2",EmulatorSettings.Overrides(catalog,engine,"test")[EmulatorSettings.ResolutionKey(engine)]);
            var profile=File.ReadAllLines(Path.Combine(directory,"retrohub-settings.profile"));
            Assert.Equal(schema.Count(s=>s.ReadOnly.Length==0),profile.Length);
            Assert.All(profile,line=>Assert.Equal(2,line.Split('\t').Length));
            if (engine != EmulatorEngine.Xbox)
            {
                var resolution = schema.Single(s => s.Key == EmulatorSettings.ResolutionKey(engine));
                EmulatorSettings.Save(catalog, engine, "test", resolution, "3");
                catalog.SetMetadataValue("graphics-resolution-test", "2");
                Assert.Null(EmulatorSettings.Prepare(catalog, engine, "test", directory));
                Assert.Contains(Uri.EscapeDataString(resolution.Key) + "\t3",
                    File.ReadAllLines(Path.Combine(directory, "retrohub-settings.profile")));
            }
            if(engine==EmulatorEngine.Xbox)
                foreach(var part in new[]{"general","input","other"})
                    Assert.DoesNotContain('\r',File.ReadAllText(Path.Combine(directory,"xemu.toml."+part+".profile")));
            // Exercise a standard and advanced native field for each runtime,
            // including global defaults, game overrides, and a second game.
            foreach(bool advanced in new[]{false,true})
            {
                var option=schema.First(s=>s.ReadOnly.Length==0&&s.Type=="bool"&&s.Advanced==advanced);
                string original=bool.Parse(option.DefaultValue)?"true":"false";
                string changed=original=="true"?"false":"true";
                EmulatorSettings.Save(catalog,engine,null,option,changed);
                EmulatorSettings.Save(catalog,engine,"override-game",option,original);
                foreach(var sample in new[]{("override-game",original),("other-game",changed)})
                {
                    EmulatorSettings.Prepare(catalog,engine,sample.Item1,directory);
                    var written=File.ReadAllLines(Path.Combine(directory,"retrohub-settings.profile"))
                        .Select(line=>line.Split('\t')).ToDictionary(pair=>Uri.UnescapeDataString(pair[0]),pair=>Uri.UnescapeDataString(pair[1]));
                    Assert.Equal(sample.Item2,written[option.Key]);
                }
                EmulatorSettings.Reset(catalog,engine,"override-game");
                EmulatorSettings.Reset(catalog,engine,null);
                Assert.Equal(bool.Parse(original),bool.Parse(EmulatorSettings.Effective(catalog,engine,"other-game",option)));
            }
        }
        Directory.Delete(directory,true);
        Assert.True(errors.Count==0,string.Join("\n",errors));
    }
    [Fact] public void EmulatorProfilesAreExcludedFromNormalSaveSync()
    {
        string root=Path.Combine(Path.GetTempPath(),"retrohub-profile-sync-"+Guid.NewGuid().ToString("N"));
        string saves=Path.Combine(root,"saves");Directory.CreateDirectory(saves);
        File.WriteAllText(Path.Combine(saves,"retrohub-settings.profile"),"device only");
        File.WriteAllText(Path.Combine(saves,"xemu.toml.other.profile"),"device only");
        var store=new FileStore(Path.Combine(root,"files"));
        Assert.Null(SaveFolder.Archive(saves,store));
        File.WriteAllText(Path.Combine(saves,"game.sav"),"progress");
        Assert.NotNull(SaveFolder.Archive(saves,store));
        Directory.Delete(root,true);
    }
}
