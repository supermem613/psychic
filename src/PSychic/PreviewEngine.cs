using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Wasmtime;

namespace PSychic;

internal enum PreviewKind { Success, Rejected, InvalidOutput, Trap, FuelExhausted }

internal readonly record struct PreviewResult(PreviewKind Kind, string? Text = null);

internal sealed class PreviewEngine : IDisposable
{
    // The proof guest uses one WebAssembly page for both input and output.
    private const int PageBytes = 65536;
    // 512 KiB one-line text peaked at 9,764,864 bytes and 84,738,723 fuel. The Rust
    // module has one private 101-entry function table. No table is imported or shared.
    private const int MemoryLimit = 16 * 1024 * 1024;
    // Same capacity as the guest exchange. Blank lines can expand when serialized as rows.
    internal const int ExchangeBytes = 4 * 1024 * 1024;
    private const ulong FuelLimit = 2 * 84_738_723;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly Engine engine;
    private readonly Lazy<Module> guest;

    static PreviewEngine()
    {
        // PowerShell does not resolve the NuGet runtime subdirectory of a script module.
        NativeLibrary.SetDllImportResolver(typeof(Engine).Assembly, (name, assembly, _) =>
            name == "wasmtime" ? NativeLibrary.Load(Path.Join(Path.GetDirectoryName(assembly.Location),
                @"runtimes\win-x64\native\wasmtime.dll")) : IntPtr.Zero);
    }

    public PreviewEngine()
    {
        // Windows hardware stack protection requires explicit trap checks.
        using var config = new Config().WithSignalsBasedTraps(false).WithFuelConsumption(true);
        engine = new Engine(config);
        guest = new(() =>
        {
            using var stream = typeof(PreviewEngine).Assembly.GetManifestResourceStream("PSychic.wasm")
                ?? throw new InvalidOperationException("Missing PSychic guest.");
            return Module.FromStream(engine, "PSychic", stream);
        });
    }

    internal PreviewResult Preview(byte[] input) => Run(null, input, FuelLimit);

    public PreviewResult Preview(byte[] moduleBytes, byte[] input, ulong fuel) => Run(moduleBytes, input, fuel);

    private PreviewResult Run(byte[]? moduleBytes, byte[] input, ulong fuel)
    {
        try
        {
            using var proof = moduleBytes == null ? null : Module.FromBytes(engine, "preview", moduleBytes);
            var module = proof ?? guest.Value;
            if (module.Imports.Count != 0)
                return new(PreviewKind.Rejected);

            using var store = new Store(engine) { Fuel = fuel };
            if (proof != null)
                store.SetLimits(memorySize: PageBytes, instances: 1, memories: 1, tables: 0);
            else
                store.SetLimits(MemoryLimit, 128, 1, 1, 1);
            var instance = new Instance(store, module);
            var memory = instance.GetMemory("memory");
            var run = instance.GetFunction<int, int, int>("preview");
            if (memory is null || run is null || input.Length > memory.GetLength())
                return new(PreviewKind.Rejected);

            int offset = instance.GetFunction<int>("input")?.Invoke() ?? (proof != null ? 0 : -1);
            int capacity = proof == null ? ExchangeBytes : input.Length;
            if (offset < 0 || input.Length > capacity || capacity > memory.GetLength() - offset)
                return new(PreviewKind.Rejected);
            input.CopyTo(memory.GetSpan(offset, input.Length));
            int length = run(offset, input.Length);
            if (length < 0 || length > capacity || length > memory.GetLength() - offset)
                return new(PreviewKind.InvalidOutput);

            string text = StrictUtf8.GetString(memory.GetSpan(offset, length));
            if (!DisplaySafe(text)) return new(PreviewKind.InvalidOutput);
            return new(PreviewKind.Success, text);
        }
        catch (TrapException trap)
        {
            return new(trap.Type == TrapCode.OutOfFuel ? PreviewKind.FuelExhausted : PreviewKind.Trap);
        }
        catch (WasmtimeException)
        {
            return new(PreviewKind.Rejected);
        }
        catch (DecoderFallbackException)
        {
            return new(PreviewKind.InvalidOutput);
        }
    }

    internal static bool DisplaySafe(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
        }
        return true;
    }

    public void Dispose()
    {
        if (guest.IsValueCreated) guest.Value.Dispose();
        engine.Dispose();
    }
}
