using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using ReimuTool;

static class InstallerTests
{
    static int passed;
    static Payload payload;
    static string testRoot;
    static int Main(string[] args)
    {
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling",false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths",false);
        testRoot=Path.GetFullPath(args.Length>0?args[0]:Path.Combine("build","test-fixtures"));
        Directory.CreateDirectory(testRoot);
        using(payload=new Payload(Assembly.GetExecutingAssembly()))
        {
            try
            {
                Run("fresh install + model + runtime integrity",Fresh);
                Run("preserve other mods and ini settings",Preserve);
                Run("legacy migration + restore original",Legacy);
                Run("enabled.txt bypass is quarantined",EnabledFlag);
                Run("enabled.txt migration rolls back on error",EnabledFlagRollback);
                Run("idempotence and optional sheath",Idempotence);
                Run("game running blocks writes",Running);
                Run("foreign mod folder is preserved",Foreign);
                Run("unknown runtime is preserved",RuntimeConflict);
                Run("rollback restores all modified files",Rollback);
                Run("reject path escape",PathEscape);
                Run("normalize game executable and bin paths",Normalize);
                Console.WriteLine("PASS: "+passed+" tests");return 0;
            }
            catch(Exception ex){Console.Error.WriteLine("FAIL: "+ex);return 1;}
        }
    }
    static void Run(string name,Action test){test();passed++;Console.WriteLine("PASS "+name);}
    static void Assert(bool value,string message){if(!value)throw new Exception(message);}
    static string Fixture(string name)
    {
        string path=Path.Combine(testRoot,name+"-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(path,"Chanbara","Binaries","Win64"));
        File.WriteAllText(Path.Combine(path,"Chanbara","Binaries","Win64","Chanbara-Win64-Shipping.exe"),"fixture only");
        return path;
    }
    static string Bin(string root,string file){return Path.Combine(root,"Chanbara","Binaries","Win64",file.Replace('/','\\'));}
    static void Put(string root,string file,string text){string p=Bin(root,file);Directory.CreateDirectory(Path.GetDirectoryName(p));File.WriteAllText(p,text,new UTF8Encoding(false));}
    static Installer Engine(string root){return new Installer(root,payload,()=>false);}
    static void Ignore(string message){}
    static void Fresh()
    {
        string root=Fixture("fresh");var i=Engine(root);i.Enable(true,Ignore);
        Assert(i.Inspect().Enabled,"install not enabled");
        foreach(string f in new[]{"UE4SS.dll","dwmapi.dll"})Assert(Payload.Hash(File.ReadAllBytes(Bin(root,f)))==Payload.Hash(payload.Get("runtime/"+f)),"runtime hash mismatch");
        Assert(Payload.Hash(File.ReadAllBytes(Bin(root,"Mods/ReimuSwapMod/Model/reimu_full.vrm")))==Payload.Hash(payload.Get("model/reimu_full.vrm")),"model mismatch");
        string script=File.ReadAllText(Bin(root,"Mods/ReimuSwapMod/Scripts/main.lua"));
        Assert(!script.Contains("__MOD_DIRECTORY__")&&script.Contains(root.Replace('\\','/')),"absolute path template not replaced");
        Assert(File.Exists(Path.Combine(i.LastBackup,"backup.json")),"backup manifest missing");
    }
    static void Preserve()
    {
        string root=Fixture("preserve");Put(root,"Mods/mods.txt","OtherMod : 1\r\n; keep this\r\nReimuSwapMod : 0\r\nReimuSwapMod : 0\r\n");
        Put(root,"UE4SS-settings.ini","[Debug]\r\nConsoleEnabled = 1\r\n[Overrides]\r\nModsFolderPath = old\r\nOtherKey = 23\r\n[Other]\r\nSomething = keep\r\n");
        var i=Engine(root);i.Enable(true,Ignore);
        string mods=File.ReadAllText(Bin(root,"Mods/mods.txt")),ini=File.ReadAllText(Bin(root,"UE4SS-settings.ini"));
        Assert(mods.Contains("OtherMod : 1")&&mods.Contains("; keep this"),"other mods lost");
        Assert(mods.Split('\n').Count(l=>l.StartsWith("ReimuSwapMod"))==1,"duplicate mod entry");
        Assert(ini.Contains("ConsoleEnabled = 1")&&ini.Contains("OtherKey = 23")&&ini.Contains("Something = keep"),"other settings lost");
        i.Restore(Ignore);Assert(!i.Inspect().Enabled,"restore did not disable");
        Assert(File.ReadAllText(Bin(root,"Mods/mods.txt")).Contains("OtherMod : 1"),"restore changed unrelated mod");
    }
    static void Legacy()
    {
        string root=Fixture("legacy");Put(root,"Mods/CharacterSwapMod/Scripts/main.lua","-- [ReimuSwap]\n-- reimu_full.vrm\n");Put(root,"Mods/mods.txt","CharacterSwapMod : 1\nOtherMod : 1\n");
        var i=Engine(root);i.Enable(true,Ignore);
        Assert(!Installer.ModEnabled(File.ReadAllText(Bin(root,"Mods/mods.txt")),"CharacterSwapMod"),"legacy double loading");
        i.Restore(Ignore);string text=File.ReadAllText(Bin(root,"Mods/mods.txt"));
        Assert(!Installer.ModEnabled(text,"CharacterSwapMod")&&!Installer.ModEnabled(text,"ReimuSwapMod"),"restore re-enabled legacy");
        Assert(Installer.ModEnabled(text,"OtherMod"),"restore disabled other mod");
    }
    static void Idempotence()
    {
        string root=Fixture("idempotence");var i=Engine(root);i.Enable(true,Ignore);i.Enable(false,Ignore);
        Assert(i.Inspect().Enabled,"second enable failed");
        string text=File.ReadAllText(Bin(root,"Mods/ReimuSwapMod/Scripts/attachments.lua"));
        Assert(text.Contains("local HIDE_SHEATH=false")&&!text.Contains("__HIDE_SHEATH__"),"hide sheath option not applied");
        i.Restore(Ignore);i.Enable(true,Ignore);Assert(i.Inspect().Enabled,"enable after restore failed");
    }
    static void EnabledFlag()
    {
        string root=Fixture("enabled-flag");Put(root,"Mods/CharacterSwapMod/Scripts/main.lua","-- [ReimuSwap]\n-- reimu_full.vrm\n");Put(root,"Mods/CharacterSwapMod/enabled.txt","legacy-flag");
        var i=Engine(root);Assert(i.Inspect().Legacy,"legacy flag not detected");i.Enable(true,Ignore);
        Assert(!File.Exists(Bin(root,"Mods/CharacterSwapMod/enabled.txt")),"legacy marker still enables old mod");
        Assert(File.ReadAllText(Path.Combine(i.LastBackup,"disabled","Mods","CharacterSwapMod","enabled.txt"))=="legacy-flag","legacy flag not preserved");
        Put(root,"Mods/ReimuSwapMod/enabled.txt","own-flag");Put(root,"Mods/mods.txt","ReimuSwapMod : 0\n");
        Assert(i.Inspect().Enabled,"own flag not detected");i.Restore(Ignore);
        Assert(!File.Exists(Bin(root,"Mods/ReimuSwapMod/enabled.txt")),"own marker still enables restored mod");
        Assert(!i.Inspect().Enabled,"restore still enabled");
    }
    static void EnabledFlagRollback()
    {
        string root=Fixture("flag-rollback");Put(root,"Mods/CharacterSwapMod/Scripts/main.lua","-- [ReimuSwap]\n-- reimu_full.vrm\n");Put(root,"Mods/CharacterSwapMod/enabled.txt","restore-this-marker");
        var i=new Installer(root,payload,()=>false,p=>{if(p.EndsWith("main.lua"))throw new IOException("simulated failure after marker move");});
        try{i.Enable(true,Ignore);throw new Exception("expected write failure");}catch(IOException){}
        Assert(File.ReadAllText(Bin(root,"Mods/CharacterSwapMod/enabled.txt"))=="restore-this-marker","marker was not restored on failure");
    }
    static void Running()
    {
        string root=Fixture("running");var i=new Installer(root,payload,()=>true);
        try{i.Enable(true,Ignore);throw new Exception("running install accepted");}catch(InvalidOperationException){}
        Assert(!File.Exists(Bin(root,"UE4SS.dll")),"running check wrote files");
    }
    static void Foreign()
    {
        string root=Fixture("foreign");Put(root,"Mods/ReimuSwapMod/Scripts/main.lua","user-owned");
        try{Engine(root).Enable(true,Ignore);throw new Exception("foreign folder overwritten");}catch(IOException){}
        Assert(File.ReadAllText(Bin(root,"Mods/ReimuSwapMod/Scripts/main.lua"))=="user-owned","foreign file changed");
    }
    static void RuntimeConflict()
    {
        string root=Fixture("runtime");Put(root,"dwmapi.dll","other proxy");
        try{Engine(root).Enable(true,Ignore);throw new Exception("unknown runtime accepted");}catch(IOException){}
        Assert(File.ReadAllText(Bin(root,"dwmapi.dll"))=="other proxy","proxy overwritten");
        Assert(!File.Exists(Bin(root,"UE4SS.dll")),"partial runtime installed");
    }
    static void Rollback()
    {
        string root=Fixture("rollback");Put(root,"UE4SS-settings.ini","[Debug]\r\nConsoleEnabled = 1\r\n");Put(root,"Mods/mods.txt","OtherMod : 1\r\n");
        byte[] mods=File.ReadAllBytes(Bin(root,"Mods/mods.txt")),ini=File.ReadAllBytes(Bin(root,"UE4SS-settings.ini"));
        int count=0;var i=new Installer(root,payload,()=>false,p=>{if(++count==5)throw new IOException("simulated write interruption");});
        try{i.Enable(true,Ignore);throw new Exception("interruption ignored");}catch(IOException){}
        Assert(mods.SequenceEqual(File.ReadAllBytes(Bin(root,"Mods/mods.txt"))) && ini.SequenceEqual(File.ReadAllBytes(Bin(root,"UE4SS-settings.ini"))), "config rollback mismatch");
        Assert(!File.Exists(Bin(root,"UE4SS.dll"))&&!File.Exists(Bin(root,"dwmapi.dll")),"new runtime remained after failure");
        Assert(!File.Exists(Bin(root,"Mods/ReimuSwapMod/.reimu-tool.json")),"marker remained after failure");
        Engine(root).Enable(true,Ignore);Assert(Engine(root).Inspect().Enabled,"retry after rollback failed");
    }
    static void PathEscape()
    {
        var i=Engine(Fixture("path"));
        foreach(string p in new[]{"../outside","C:\\Windows\\x","Mods/../../outside"})
            try{i.SafePath(p);throw new Exception("path escape accepted");}catch(InvalidDataException){}
    }
    static void Normalize()
    {
        string root=Fixture("normalize");
        Assert(Installer.NormalizeGameRoot(Bin(root,"Chanbara-Win64-Shipping.exe"))==root,"exe normalization");
        Assert(Installer.NormalizeGameRoot(Bin(root,""))==root,"bin normalization");
    }
}
