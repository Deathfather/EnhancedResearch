using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;

// Load the packaged binaries in a detached process; no running Torch server, world or player storage.
internal static class Program
{
    private const string Research = "EnhancedResearch.Server.v1";
    private const string Tools = "EnhancedWeldersGrinders.Server.v1";
    private const BindingFlags Internal = BindingFlags.NonPublic | BindingFlags.Static;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 2 || args.Length > 3) throw new ArgumentException("Expected Torch root, extracted plugin directory and optional game binaries directory.");
        string torch = Path.GetFullPath(args[0]), plugin = Path.GetFullPath(args[1]);
        var game = args.Length == 3 ? Path.GetFullPath(args[2]) : Path.Combine(torch, "DedicatedServer64");
        AppDomain.CurrentDomain.AssemblyResolve += (_, request) => {
            string name = new AssemblyName(request.Name).Name;
            foreach (var path in new[] { plugin, torch, game })
                foreach (var ext in new[] { ".dll", ".exe" })
                    if (File.Exists(Path.Combine(path, name + ext))) return Assembly.LoadFrom(Path.Combine(path, name + ext));
            return null;
        };
        try
        {
            var assembly = Assembly.LoadFrom(Path.Combine(plugin, "EnhancedResearch.Torch.dll"));
            var entry = assembly.GetExportedTypes().Single(t => !t.IsAbstract &&
                t.GetInterfaces().Any(i => i.FullName == "Torch.API.Plugins.ITorchPlugin"));
            Check(entry.FullName == "EnhancedResearch.Torch.ResearchPlugin", "one Research entry " + assembly.GetName().Version);
            var api = assembly.GetType("EnhancedResearch.Torch.ResearchAuthorizationApi", true);
            var permissions = assembly.GetType("EnhancedWeldersGrinders.ResearchPatches", true);
            var access = permissions.GetField("Authorizer", Internal).GetValue(null);
            var definition = Activator.CreateInstance(api.GetMethod("CanUse").GetParameters()[1].ParameterType);
            Check((bool)access.GetType().GetProperty("Enabled").GetValue(access) &&
                !(bool)access.GetType().GetMethod("CanUse").Invoke(access, new object[] { 123L, definition }),
                "embedded tools deny work without an initialized Research service");
            var commands = assembly.GetType("EnhancedWeldersGrinders.ShipToolsCommands", true);
            var managerType = Assembly.LoadFrom(Path.Combine(torch, "Torch.dll")).GetType("Torch.Commands.CommandManager", true);
            var manager = managerType.GetConstructors().Single().Invoke(new object[] { null, '!' });
            var instance = FormatterServices.GetUninitializedObject(entry);
            managerType.GetMethod("RegisterPluginCommands").Invoke(manager, new[] { instance });
            managerType.GetMethod("RegisterCommandModule").Invoke(manager, new[] { commands, instance });
            var tree = managerType.GetProperty("Commands").GetValue(manager);
            foreach (var command in new[] { "research finish", "shiptools status", "shiptools queue" })
                Check(!commands.IsPublic && tree.GetType().GetMethod("GetCommand", new[] { typeof(string), typeof(string).MakeByRefType() })
                    .Invoke(tree, new object[] { command, "" }) != null, "Torch registers !" + command);

            var harmony = Assembly.LoadFrom(Path.Combine(torch, "0Harmony.dll")).GetType("HarmonyLib.Harmony", true);
            var research = Activator.CreateInstance(harmony, Research);
            var hostType = assembly.GetType("EnhancedWeldersGrinders.ShipToolsHost", true);
            using (var host = (IDisposable)Activator.CreateInstance(hostType, plugin))
            {
                try
                {
                    entry.GetMethod("InstallPatches", Internal).Invoke(null, new[] { research });
                    hostType.GetMethod("Initialize").Invoke(host, null);
                    Check((bool)permissions.GetField("Installed", Internal).GetValue(null) &&
                        (bool)hostType.GetField("patched", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(host),
                        "tool authorization and work hooks installed without fallback");
                    var patched = ((IEnumerable<MethodBase>)harmony.GetMethod("GetAllPatchedMethods").Invoke(null, null)).ToArray();
                    Func<MethodBase, string, bool> owned = (method, id) => {
                        var info = harmony.GetMethod("GetPatchInfo").Invoke(null, new object[] { method });
                        return info != null && ((IEnumerable<string>)info.GetType().GetProperty("Owners").GetValue(info)).Contains(id);
                    };
                    foreach (var name in new[] { "BuildBlocksRequest", "BuildBlocksAreaRequest", "BuildBlockRequestInternal", "CanUse" })
                        Check(patched.Any(m => m.Name == name && owned(m, Research)), "native research guard " + name);
                    VerifyWorkshop(assembly, harmony, patched.Single(m => m.Name == "DownloadWorldModsBlockingInternal" && owned(m, Research)));
                    foreach (var name in new[] { "MyShipWelder.Activate", "MyShipGrinder.Activate", "MySlimBlock.IncreaseMountLevel",
                        "MyShipWelder.FindProjectedBlocks", "MyProjectorBase.BuildInternal" })
                        Check(patched.Any(m => m.DeclaringType.Name + "." + m.Name == name && owned(m, Tools)), "native tools guard " + name);
                    var welder = patched.Single(m => m.Name == "Activate" && m.DeclaringType.Name == "MyShipWelder");
                    Check(owned(welder, Research), "Research upgrades and tool protection coexist");
                    host.Dispose();
                    Check(owned(welder, Research) && !patched.Any(m => owned(m, Tools)), "tool shutdown preserves Research hooks");
                }
                finally { harmony.GetMethod("UnpatchAll").Invoke(research, new object[] { Research }); }
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    private static bool reachedDownload;
    private static bool StopDownload()
    {
        reachedDownload = true;
        return false;
    }

    private static void VerifyWorkshop(Assembly assembly, Type harmony, MethodBase download)
    {
        const string id = "EnhancedResearch.Test.NoNetwork";
        var probe = Activator.CreateInstance(harmony, id);
        var patch = harmony.GetMethod("Patch");
        var prefixType = patch.GetParameters()[1].ParameterType;
        var prefix = Activator.CreateInstance(prefixType, typeof(Program).GetMethod(nameof(StopDownload), Internal));
        prefixType.GetField("priority").SetValue(prefix, 0);
        prefixType.GetField("after").SetValue(prefix, new[] { Research });
        var args = new object[patch.GetParameters().Length];
        args[0] = download;
        args[1] = prefix;
        patch.Invoke(probe, args);
        try
        {
            var setup = assembly.GetType("EnhancedResearch.Torch.WorkshopInterfaces", true).GetMethod("Configure", Internal);
            var settings = Activator.CreateInstance(setup.GetParameters()[0].ParameterType);
            setup.Invoke(null, new[] { settings });
            var listType = download.GetParameters()[0].ParameterType;
            var item = listType.GetGenericArguments()[0];
            Func<ulong, object> steam = value => Activator.CreateInstance(item, value, "Steam");
            Func<object, ulong> readId = value => (ulong)item.GetField("PublishedFileId").GetValue(value);
            Func<System.Collections.IList, bool> run = list => {
                reachedDownload = false;
                download.Invoke(null, new object[] { list, null });
                return reachedDownload;
            };
            Func<System.Collections.IList> empty = () => (System.Collections.IList)Activator.CreateInstance(listType);
            var mods = empty();
            Check(run(mods) && mods.Cast<object>().Select(readId).SequenceEqual(new ulong[] {3855812688}) &&
                mods.Cast<object>().All(m => (bool)item.GetField("IsDependency").GetValue(m)), "empty world requests only the combined Steam interface");
            Check(run(mods) && mods.Count == 1, "duplicate-free repeated startup");
            mods = empty();
            mods.Add(steam(3015870533));
            mods.Add(steam(1939935505));
            Check(run(mods) && mods.Cast<object>().Select(readId).SequenceEqual(new ulong[] {3015870533,1939935505,3820743815}),
                "Core Alpha selects Alpha and preserves existing order");
            Check(run(mods) && mods.Count == 3, "existing Alpha and other mods unchanged");
            mods.Add(steam(3855812688));
            Check(!run(mods) && mods.Count == 4, "conflicting Research clients stop before download");
            mods = empty();
            var inherited = steam(3820977263);
            item.GetField("IsDependency").SetValue(inherited, true);
            mods.Add(inherited);
            Check(run(mods) && mods.Count == 1 && readId(mods[0]) == 3855812688, "retire auto-loaded legacy tools on upgrade");
            mods = empty();
            mods.Add(steam(3820977263));
            Check(run(mods) && run(mods) && mods.Cast<object>().Select(readId).SequenceEqual(new ulong[] {3820977263,3855812688}),
                "preserve explicitly installed legacy tools without adding duplicates");
            mods = empty();
            mods.Add(steam(3820743815));
            Check(run(mods) && mods.Count == 1 && readId(mods[0]) == 3820743815, "existing Research branch stays the only client");
            settings.GetType().GetProperty("AutoLoadWorkshopInterfaces").SetValue(settings, false);
            setup.Invoke(null, new[] { settings });
            mods = empty();
            Check(run(mods) && mods.Count == 0, "manual Workshop management supported");
        }
        finally { harmony.GetMethod("UnpatchAll").Invoke(probe, new object[] { id }); }
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }
}
