using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using GameLogger = MegaCrit.Sts2.Core.Logging.Logger;

namespace AutoAnthonyCombatSolverBridge;

[ModInitializer(nameof(Initialize))]
public partial class MainFile : Node
{
    public static void Initialize()
    {
        var logger = new GameLogger("AutoAnthonyCombatSolverBridge", LogType.Generic);
        try
        {
            var solver = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "CombatSolver");
            if (solver is null) throw new InvalidOperationException("未加载 CombatSolver");
            var hot = solver.GetType("CombatSolver.HotKernel.HotRootBuilder") != null;
            if (!hot && solver.GetType("CombatSolver.Engine.InCombat.Simulation.CombatPredictionSimulator") is null)
                throw new NotSupportedException("求解器缺少已适配的战斗引擎接口");
            var module = LoadModule(hot);
            var entry = module.GetType(hot ? "AutoAnthonyCombatSolverBridge.HotKernel.HotBridge" : typeof(MainFile).FullName!, true)!;
            entry.GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
            if (hot) logger.Info("[AA-CS Bridge] C# HotKernel 适配已启用。未验证的生成牌效果按保守策略处理。");
        }
        catch (Exception error)
        {
            logger.Error($"[AA-CS Bridge] 桥初始化失败。{error.GetBaseException()}");
        }
    }

    // Load exactly one backend. In particular, the game's mod type scanner must never
    // resolve old mirror signatures against HotKernel, or HotKernel signatures against 0.x.
    internal static Assembly LoadModule(bool hot)
    {
        var host = typeof(MainFile).Assembly;
        var resource = hot ? "Bridge.Hot.dll" : "Bridge.Legacy.br";
        using var stream = host.GetManifestResourceStream(resource) ?? throw new FileNotFoundException(resource);
        using var image = new MemoryStream();
        if (hot) stream.CopyTo(image);
        else
        {
            using var compressed = new BrotliStream(stream, CompressionMode.Decompress);
            compressed.CopyTo(image);
        }
        image.Position = 0;
        var hostContext = AssemblyLoadContext.GetLoadContext(host)!;
        // HotKernel and the game must share the exact CombatState and AbstractModel types.
        // The archived bridge has the host's own assembly name, so it needs a private
        // context whose dependencies are resolved by the host before the default binder.
        AssemblyLoadContext context = hot ? hostContext : new LegacyContext(hostContext);
        return context.LoadFromStream(image);
    }

    private sealed class LegacyContext(AssemblyLoadContext host) : AssemblyLoadContext("AACSBridge.Legacy")
    {
        protected override Assembly? Load(AssemblyName name)
        {
            var loaded = host.Assemblies.FirstOrDefault(a => AssemblyName.ReferenceMatchesDefinition(a.GetName(), name))
                ?? AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => AssemblyName.ReferenceMatchesDefinition(a.GetName(), name));
            return loaded ?? host.LoadFromAssemblyName(name);
        }
    }
}
