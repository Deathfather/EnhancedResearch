using System;
using System.Reflection;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;

namespace EnhancedWeldersGrinders
{
    internal interface IResearchAuthorizer
    {
        bool Enabled { get; }
        bool CanUse(long identityId, MyDefinitionId definition);
    }

#if PROGRESSION_HOSTED_SHIP_TOOLS
    // The combined plugin has exactly one authority, including during world startup and shutdown.
    internal sealed class ResearchAccess : IResearchAuthorizer
    {
        public bool Enabled => true;

        public bool CanUse(long identityId, MyDefinitionId definition)
        {
            try
            {
                return EnhancedResearch.Torch.ResearchAuthorizationApi.IsReady &&
                    EnhancedResearch.Torch.ResearchAuthorizationApi.CanUse(identityId, definition);
            }
            catch (Exception) { return false; }
        }
    }
#else
    /// <summary>
    /// Optional server-to-server bridge. A present but unavailable Research backend always denies;
    /// absence alone permits native research policy. Call with an authoritative actor on the game thread.
    /// </summary>
    internal sealed class ResearchAccess : IResearchAuthorizer
    {
        private const string AssemblyName = "EnhancedResearch.Torch";
        private const string ApiName = "EnhancedResearch.Torch.ResearchAuthorizationApi";
        private static volatile Assembly researchAssembly;
        private readonly Func<bool> present, vanillaEnabled;
        private readonly Func<Type> api;
        private readonly Func<long, MyDefinitionId, bool> vanillaCanUse;
        private readonly object bindingGate = new object();
        private bool bindingAttempted;
        private Func<bool> ready;
        private Func<long, MyDefinitionId, bool> authorize;

        static ResearchAccess()
        {
            // One initial inventory, then only assembly-load notifications. Target checks never
            // enumerate assemblies, scan players, or load plugin binaries from disk.
            AppDomain.CurrentDomain.AssemblyLoad += AssemblyLoaded;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) ObserveAssembly(assembly);
        }

        internal ResearchAccess(Func<bool> present = null, Func<Type> api = null, Func<bool> vanillaEnabled = null,
            Func<long, MyDefinitionId, bool> vanillaCanUse = null)
        {
            this.present = present ?? (() => researchAssembly != null);
            this.api = api ?? (() => researchAssembly?.GetType(ApiName, false, false));
            this.vanillaEnabled = vanillaEnabled ?? (() => MySession.Static?.Settings?.EnableResearch == true);
            this.vanillaCanUse = vanillaCanUse ?? NativeCanUse;
        }

        public bool Enabled
        {
            get
            {
                try { return present() || vanillaEnabled(); }
                catch (Exception) { return true; } // Unknown policy must require authorization.
            }
        }

        public bool CanUse(long identityId, MyDefinitionId definition)
        {
            try
            {
                if (present())
                {
                    BindOnce();
                    // Readiness and unlocks are deliberately live, even after a previous success.
                    return ready != null && authorize != null && ready() && authorize(identityId, definition);
                }
                return !vanillaEnabled() || vanillaCanUse(identityId, definition);
            }
            catch (Exception) { return false; }
        }

        private void BindOnce()
        {
            lock (bindingGate)
            {
                if (bindingAttempted) return;
                bindingAttempted = true;
                var type = api();
                if (type == null || !type.IsVisible || !type.IsClass || !type.IsAbstract || !type.IsSealed || type.ContainsGenericParameters) return;
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
                var version = type.GetField("Version", flags);
                if (version == null || version.FieldType != typeof(int) || !version.IsLiteral ||
                    !(version.GetRawConstantValue() is int) || (int)version.GetRawConstantValue() != 1) return;
                var readiness = type.GetProperty("IsReady", flags);
                var getter = readiness?.GetGetMethod(false);
                if (readiness == null || readiness.PropertyType != typeof(bool) || readiness.GetIndexParameters().Length != 0 ||
                    getter == null || !getter.IsStatic || getter.GetParameters().Length != 0) return;
                var method = type.GetMethod("CanUse", flags, null, new[] { typeof(long), typeof(MyDefinitionId) }, null);
                if (method == null || method.ReturnType != typeof(bool) || method.ContainsGenericParameters) return;
                // Publish a complete binding only after both exact signatures have been checked.
                var boundReady = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter);
                var boundAuthorize = (Func<long, MyDefinitionId, bool>)Delegate.CreateDelegate(typeof(Func<long, MyDefinitionId, bool>), method);
                ready = boundReady; authorize = boundAuthorize;
            }
        }

        private static bool NativeCanUse(long identityId, MyDefinitionId definition)
        {
            var component = MySessionComponentResearch.Static;
            return component != null && component.CanUse(identityId, definition);
        }

        private static void AssemblyLoaded(object sender, AssemblyLoadEventArgs args) => ObserveAssembly(args.LoadedAssembly);
        private static void ObserveAssembly(Assembly assembly)
        {
            try
            {
                if (string.Equals(assembly.GetName().Name, AssemblyName, StringComparison.OrdinalIgnoreCase)) researchAssembly = assembly;
            }
            catch (Exception) { }
        }
    }
#endif
}
