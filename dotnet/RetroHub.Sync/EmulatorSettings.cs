using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace RetroHub.Sync;

public sealed class EmulatorSetting
{
    public string Key { get; set; } = "";
    public string Section { get; set; } = "";
    public string Label { get; set; } = "";
    public string Type { get; set; } = "string";
    public string DefaultValue { get; set; } = "";
    public string ReadOnly { get; set; } = "";
    public bool Advanced { get; set; }
    public bool Restart { get; set; }
    public double Minimum { get; set; }
    public double Maximum { get; set; }
    public double Step { get; set; }
    public int ChoiceMin { get; set; }
    public string[] Choices { get; set; } = [];
    public string[] ChoiceValues { get; set; } = [];
    public string[] Values => ChoiceValues.Length == Choices.Length && Choices.Length > 0 ? ChoiceValues
        : Choices.Select((label, i) => Type is "int" or "uint" ? (ChoiceMin+i).ToString(CultureInfo.InvariantCulture) : label).ToArray();
    public string Validate(string value)
    {
        if (ReadOnly.Length > 0) throw new InvalidOperationException(ReadOnly);
        if (value.Length > 16384 || value.Any(c => c is '\0' or '\r' or '\n')) throw new ArgumentException("Use a single value without line breaks.");
        if (Choices.Length > 0 && !Values.Contains(value)) throw new ArgumentException("Choose one of the emulator's supported values.");
        if (Type == "bool") return bool.TryParse(value, out var b) ? b ? "true" : "false" : throw new ArgumentException("Choose true or false.");
        double number = 0;
        if (Type is "int" or "uint")
        {
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer) || (Type == "uint" && integer < 0)) throw new ArgumentException("Enter a whole number.");
            number = integer;
        }
        else if (Type == "float" && (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) || !double.IsFinite(number))) throw new ArgumentException("Enter a finite number.");
        if (Type is "int" or "uint" or "float" && value != DefaultValue && Maximum > Minimum && (number < Minimum || number > Maximum)) throw new ArgumentException($"Use a value from {Minimum} to {Maximum}.");
        return value;
    }
    public string Display(string value) { int i = Array.IndexOf(Values, value); return i >= 0 ? Choices[i] : value; }
}

public static class EmulatorSettings
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SchemaCall(IntPtr buffer, int capacity);
    static readonly Dictionary<EmulatorEngine, IReadOnlyList<EmulatorSetting>> Schemas = new();
    static readonly List<nint> Modules = new(); // Schema delegates and core globals must remain loaded.
    public static IReadOnlyList<EmulatorSetting> Schema(EmulatorEngine engine)
    {
        lock (Schemas)
        {
            if (Schemas.TryGetValue(engine, out var cached)) return cached;
            var (path, symbol) = EmuLibrary.SettingsRuntime(engine);
            nint module = NativeLibrary.Load(path);
            if (!NativeLibrary.TryGetExport(module, symbol, out var address)) { NativeLibrary.Free(module); throw new NotSupportedException("This emulator needs a native settings update on this device."); }
            Modules.Add(module);
            var call = Marshal.GetDelegateForFunctionPointer<SchemaCall>(address);
            int size = call(0, 0);
            if (size is < 3 or > 2097152) throw new IOException("The emulator returned an invalid settings schema.");
            var memory = Marshal.AllocHGlobal(size);
            try
            {
                if (call(memory, size) != size) throw new IOException("The settings schema changed while reading it.");
                var rows = JsonSerializer.Deserialize<List<EmulatorSetting>>(Marshal.PtrToStringUTF8(memory)!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
                if (rows.Count > 4096 || rows.Any(r => r.Key.Length is 0 or > 512) || rows.Select(r => r.Key).Distinct().Count() != rows.Count) throw new IOException("Invalid setting keys.");
                return Schemas[engine] = rows;
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
    }
    static string Storage(EmulatorEngine engine, string? game) => $"emulator-settings-v1-{engine}-{game ?? "defaults"}";
    public static string ResolutionKey(EmulatorEngine engine)=>engine switch
    {
        EmulatorEngine.Pcsx2 or EmulatorEngine.ArmsX2=>"EmuCore/GS/upscale_multiplier",
        EmulatorEngine.Dolphin=>"Graphics/Settings/InternalResolution",
        EmulatorEngine.Ppsspp=>"Graphics/InternalResolution",
        _=>"Graphics/scale"
    };
    public static Dictionary<string,string> Overrides(Catalog catalog, EmulatorEngine engine, string? game)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string,string>>(catalog.MetadataValue(Storage(engine,game), "{}")) ?? new(); }
        catch (JsonException) { return new(); }
    }
    public static string Effective(Catalog catalog, EmulatorEngine engine, string? game, EmulatorSetting setting)
    {
        if (game is not null && Overrides(catalog,engine,game).TryGetValue(setting.Key,out var own)) return own;
        return Overrides(catalog,engine,null).GetValueOrDefault(setting.Key,setting.DefaultValue);
    }
    public static void Save(Catalog catalog, EmulatorEngine engine, string? game, EmulatorSetting setting, string? value)
    {
        var values = Overrides(catalog,engine,game);
        if(value is null) values.Remove(setting.Key); else values[setting.Key] = setting.Validate(value);
        catalog.SetMetadataValue(Storage(engine,game),JsonSerializer.Serialize(values));
        if(game is not null && setting.Key==ResolutionKey(engine)) catalog.SetMetadataValue("graphics-resolution-"+game, "");
    }
    public static void Reset(Catalog catalog, EmulatorEngine engine, string? game)
    {
        catalog.SetMetadataValue(Storage(engine,game), "{}");
        if(game is not null)catalog.SetMetadataValue("graphics-resolution-"+game, "");
    }
    public static int? Prepare(Catalog catalog, EmulatorEngine engine, string game, string directory)
    {
        var rows = Schema(engine).Where(r => r.ReadOnly.Length == 0).ToArray();
        int? legacyResolution = null;
        if (engine != EmulatorEngine.Xbox &&
            int.TryParse(catalog.MetadataValue("graphics-resolution-" + game), out var legacy) &&
            legacy is >= 1 and <= 4)
        {
            var resolution = rows.FirstOrDefault(r => r.Key == ResolutionKey(engine));
            if (resolution is null)
                legacyResolution = legacy;
            else if (!Overrides(catalog, engine, game).ContainsKey(resolution.Key))
                Save(catalog, engine, game, resolution, legacy.ToString(CultureInfo.InvariantCulture));
        }
        var defaults = Overrides(catalog,engine,null); var own = Overrides(catalog,engine,game);
        var values = new Dictionary<string,string>();
        foreach(var row in rows)
        {
            var value = own.GetValueOrDefault(row.Key,defaults.GetValueOrDefault(row.Key,row.DefaultValue));
            try { values[row.Key]=row.Validate(value); } catch(ArgumentException) { values[row.Key]=row.Validate(row.DefaultValue); }
        }
        Directory.CreateDirectory(directory);
        Write(Path.Combine(directory,"retrohub-settings.profile"), string.Join('\n',values.Select(v=>Uri.EscapeDataString(v.Key)+"\t"+Uri.EscapeDataString(v.Value)))+"\n");
        if(engine == EmulatorEngine.Xbox && !OperatingSystem.IsAndroid())
        {
            foreach(var part in new[]{"general","input","other"})
            {
                var output=new StringBuilder();
                foreach(var group in rows.GroupBy(r=>r.Section))
                {
                    bool direct=group.Key is "general" or "input";
                    if((direct?group.Key:"other")!=part)continue;
                    if(!direct)output.Append('[').Append(group.Key).AppendLine("]");
                    foreach(var row in group) output.Append(row.Key.Split('/')[^1]).Append(" = ").AppendLine(row.Type=="string"?JsonSerializer.Serialize(values[row.Key]):values[row.Key]);
                }
                // The native writer uses Windows text mode, which expands LF.
                // A CRLF fragment would become CRCRLF and break TOML parsing.
                Write(Path.Combine(directory,"xemu.toml."+part+".profile"),output.ToString().ReplaceLineEndings("\n"));
            }
        }
        return legacyResolution;
    }
    static void Write(string path,string text)
    {
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temporary,text,new UTF8Encoding(false));File.Move(temporary,path,true); }
        finally { if(File.Exists(temporary))File.Delete(temporary); }
    }
}

internal static partial class EmuLibrary
{
    internal static (string Path,string Symbol) SettingsRuntime(EmulatorEngine engine)
    {
        bool ps2=engine is EmulatorEngine.Pcsx2 or EmulatorEngine.ArmsX2;
        string file = engine switch
        {
            EmulatorEngine.Dolphin => OperatingSystem.IsWindows()?"dolphin_runtime.dll":OperatingSystem.IsAndroid()?"libdolphin_runtime.so":"libdolphin_runtime.dylib",
            EmulatorEngine.Xbox when OperatingSystem.IsAndroid()=>"libhakux_runtime.so",
            EmulatorEngine.Ppsspp when OperatingSystem.IsAndroid()=>"libppsspp_runtime.so",
            _=>LibraryNames()[0]
        };
        string Locate(string relative)=>_libraryDirectory is {} directory && File.Exists(Path.Combine(directory,relative))?Path.Combine(directory,relative):RuntimePath(relative);
        string path=OperatingSystem.IsWindows()&&ps2?Locate(NativeCoreRuntime.RelativePath)
            :OperatingSystem.IsWindows()&&engine==EmulatorEngine.Ppsspp?Locate(NativeCoreRuntime.PspRelativePath)
            :Path.Combine(_libraryDirectory??AppContext.BaseDirectory,file);
        string prefix=ps2?"ps2":engine==EmulatorEngine.Ppsspp?"ppsspp":engine==EmulatorEngine.Dolphin?"dolphin":OperatingSystem.IsAndroid()?"hakux":"xbox";
        return(path,"rh_"+prefix+"_settings_json");
    }
}
