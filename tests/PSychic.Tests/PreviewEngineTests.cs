using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text;
using Wasmtime;

namespace PSychic.Tests;

public sealed class PreviewEngineTests
{
    // The successful guest consumed 5 fuel units in Wasmtime 50.0.1.
    private const ulong ProofFuel = 2 * 5;
    private static byte[] Guest(string body) => Module.ConvertText($"""
        (module
          (memory (export "memory") 1)
          (func (export "preview") (param i32 i32) (result i32)
            {body}))
        """);

    private static readonly byte[] ChangeFirstByte =
        Guest("local.get 0 i32.const 72 i32.store8 local.get 1");

    [Fact]
    public void ExpandedGuestOutputIsCheckedAfterDecoding()
    {
        Assert.Null(PanelContent.Decode("""[1,["\u001b[31m"]]""", 1, false));
        Assert.Null(PanelContent.Decode("""[1,["first\nsecond"]]""", 1, false));
        Assert.Null(PanelContent.Decode("""[2,["first","second"]]""", 1, false));
        Assert.Null(PanelContent.Decode("""[1,[{"path":"file"}]]""", 1, false));
        var valid = PanelContent.Decode("""[2,["first"]]""", 1, true);
        Assert.Equal("first  (...)", valid?.Summary);
    }

    [Fact]
    public void ReturnsGuestOutputWithoutMutatingHostInput()
    {
        using var engine = new PreviewEngine();
        byte[] input = "hello"u8.ToArray();
        var result = engine.Preview(ChangeFirstByte, input, ProofFuel);
        Assert.Equal(new PreviewResult(PreviewKind.Success, "Hello"), result);
        Assert.Equal("hello", Encoding.UTF8.GetString(input));
        var readPastInput = Guest("i32.const 1");
        Assert.Equal(PreviewKind.InvalidOutput, engine.Preview(readPastInput, [], ProofFuel).Kind);
    }

    [Fact]
    public void UsesGuestOwnedExchangeMemoryAndValidatesItsBounds()
    {
        // Wasmtime charged 4,106 units including the initialized data segment.
        const ulong exchangeFuel = 2 * 4106;
        using var engine = new PreviewEngine();
        byte[] module = Module.ConvertText("""
            (module
              (memory (export "memory") 1)
              (data (i32.const 0) "immutable")
              (func (export "input") (result i32) i32.const 65531)
              (func (export "preview") (param i32 i32) (result i32)
                i32.const 0 i32.load8_u i32.const 105 i32.ne if unreachable end
                local.get 1))
            """);
        Assert.Equal(new PreviewResult(PreviewKind.Success, "hello"),
            engine.Preview(module, "hello"u8.ToArray(), exchangeFuel));
        Assert.Equal(PreviewKind.Rejected, engine.Preview(module, "longer"u8.ToArray(), exchangeFuel).Kind);
    }

    [Fact]
    public void RejectedGuestsAndTrapsLeaveTheSamePowerShellSessionUsable()
    {
        using var session = PowerShell.Create(InitialSessionState.CreateDefault2());
        using var engine = new PreviewEngine();
        var state = session.Runspace.SessionStateProxy;
        state.SetVariable("engine", engine);
        state.SetVariable("inputBytes", "hello"u8.ToArray());
        state.SetVariable("budget", ProofFuel);

        PreviewResult Invoke(byte[] guest)
        {
            state.SetVariable("guest", guest);
            session.Commands.Clear();
            var output = session.AddScript("$engine.Preview($guest, $inputBytes, $budget)").Invoke<PreviewResult>();
            Assert.False(session.HadErrors, string.Join(Environment.NewLine, session.Streams.Error));
            return Assert.Single(output);
        }

        var cases = new (byte[] Guest, PreviewKind Kind)[]
        {
            (Module.ConvertText("""(module (import "env" "callback" (func)))"""), PreviewKind.Rejected),
            (Module.ConvertText("""(module (import "wasi_snapshot_preview1" "fd_write" (func)))"""), PreviewKind.Rejected),
            (Module.ConvertText("""
                (module (memory (export "memory") 2)
                  (func (export "preview") (param i32 i32) (result i32) local.get 1))
                """), PreviewKind.Rejected),
            (Guest("i32.const 65537"), PreviewKind.InvalidOutput),
            (Guest("i32.const -1"), PreviewKind.InvalidOutput),
            (Guest("i32.const 0 i32.const 27 i32.store8 i32.const 1"), PreviewKind.InvalidOutput),
            (Guest("i32.const 0 i32.const 255 i32.store8 i32.const 1"), PreviewKind.InvalidOutput),
            (Guest("unreachable"), PreviewKind.Trap),
            (Guest("(loop br 0) i32.const 0"), PreviewKind.FuelExhausted),
        };
        foreach (var (guest, kind) in cases)
        {
            Assert.Equal(new PreviewResult(kind), Invoke(guest));
            Assert.Equal(new PreviewResult(PreviewKind.Success, "Hello"), Invoke(ChangeFirstByte));
        }
    }
}
