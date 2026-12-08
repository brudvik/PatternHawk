using PatternHawk.Decoding.Sid;

namespace PatternHawk.Tests.Sid;

public class Cpu6510Tests
{
    /// <summary>64 KB of plain RAM, counting cycles.</summary>
    private sealed class FlatBus : ICpuBus
    {
        public readonly byte[] Ram = new byte[0x10000];
        public long Cycles;
        public bool Irq;

        public byte Read(ushort address)
        {
            Cycles++;
            return Ram[address];
        }

        public void Write(ushort address, byte value)
        {
            Cycles++;
            Ram[address] = value;
        }

        public bool IrqSampled => Irq;

        public bool TakeNmi() => false;
    }

    private static (Cpu6510 Cpu, FlatBus Bus) Machine(ushort at, params byte[] code)
    {
        var bus = new FlatBus();
        code.CopyTo(bus.Ram, at);
        var cpu = new Cpu6510(bus);
        cpu.Reset(at);
        return (cpu, bus);
    }

    [Theory]
    [InlineData(new byte[] { 0xA9, 0x01 }, 2)] // LDA #
    [InlineData(new byte[] { 0xAD, 0x00, 0x20 }, 4)] // LDA abs
    [InlineData(new byte[] { 0xBD, 0xFF, 0x20 }, 5)] // LDA abs,X crossing a page (X=1)
    [InlineData(new byte[] { 0x9D, 0x00, 0x20 }, 5)] // STA abs,X
    [InlineData(new byte[] { 0xEE, 0x00, 0x20 }, 6)] // INC abs
    [InlineData(new byte[] { 0x20, 0x00, 0x30 }, 6)] // JSR
    [InlineData(new byte[] { 0xB1, 0x10 }, 5)] // LDA (zp),Y
    [InlineData(new byte[] { 0x91, 0x10 }, 6)] // STA (zp),Y
    [InlineData(new byte[] { 0x48 }, 3)] // PHA
    [InlineData(new byte[] { 0x68 }, 4)] // PLA
    public void Instructions_take_their_documented_cycles(byte[] code, int cycles)
    {
        var (cpu, bus) = Machine(0x1000, code);
        cpu.X = 1;
        cpu.Step();
        Assert.Equal(cycles, bus.Cycles);
    }

    [Fact]
    public void Read_modify_write_writes_the_old_value_first()
    {
        var (cpu, bus) = Machine(0x1000, 0xEE, 0x00, 0x20); // INC $2000
        bus.Ram[0x2000] = 0x41;
        cpu.Step();
        Assert.Equal(0x42, bus.Ram[0x2000]);
    }

    [Fact]
    public void An_interrupt_is_taken_only_after_cli_has_run_one_more_instruction()
    {
        // CLI; NOP; ...: the IRQ comes after the NOP (the poll during CLI still sees I set).
        var (cpu, bus) = Machine(0x1000, 0x58, 0xEA, 0xEA);
        bus.Ram[0xFFFE] = 0x00;
        bus.Ram[0xFFFF] = 0x40;
        bus.Irq = true;
        cpu.Step(); // CLI
        cpu.Step(); // NOP
        Assert.Equal(0x1002, cpu.PC);
        cpu.Step(); // the interrupt
        Assert.Equal(0x4000, cpu.PC);
    }

    [Fact]
    public void Decimal_mode_adds_in_bcd()
    {
        var (cpu, _) = Machine(0x1000, 0xF8, 0x18, 0xA9, 0x19, 0x69, 0x28); // SED CLC LDA #$19 ADC #$28
        for (var i = 0; i < 4; i++) cpu.Step();
        Assert.Equal(0x47, cpu.A);
    }

    /// <summary>
    /// Klaus Dormann's 6502 functional test (GPL, so not in the repository): runs when a copy is in
    /// artifacts/cpu-tests/6502_functional_test.bin. It ends in a JMP * at $3469 when every test passes.
    /// </summary>
    [Fact]
    public void Passes_the_6502_functional_test_when_present()
    {
        var path = FindArtifact("cpu-tests/6502_functional_test.bin");
        if (path is null) return;
        var bus = new FlatBus();
        File.ReadAllBytes(path).CopyTo(bus.Ram, 0);
        var cpu = new Cpu6510(bus);
        cpu.Reset(0x0400);
        ushort last = 0xFFFF;
        for (long i = 0; i < 200_000_000; i++)
        {
            cpu.Step();
            if (cpu.PC == last) break;
            last = cpu.PC;
        }
        Assert.Equal(0x3469, cpu.PC);
    }

    internal static string? FindArtifact(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "artifacts", relative);
            if (File.Exists(path)) return path;
        }
        return null;
    }
}
