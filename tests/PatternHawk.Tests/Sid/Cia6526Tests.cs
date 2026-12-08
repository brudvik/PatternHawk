using PatternHawk.Decoding.Sid;

namespace PatternHawk.Tests.Sid;

/// <summary>
/// The CIA's timer pipeline, cycle by cycle. Each step is one cycle: the chip clocks, then the CPU's access of that
/// cycle sees the result (as on the real bus).
/// </summary>
public class Cia6526Tests
{
    private static Cia6526 Stopped(int latch)
    {
        var cia = new Cia6526(ntsc: false);
        cia.Write(0x04, (byte)latch);
        cia.Write(0x05, (byte)(latch >> 8)); // stopped: loads the counter next cycle
        cia.Clock();
        return cia;
    }

    private static int[] ReadEachCycle(Cia6526 cia, int cycles)
    {
        var values = new int[cycles];
        for (var i = 0; i < cycles; i++)
        {
            cia.Clock();
            values[i] = cia.Read(0x04);
        }
        return values;
    }

    [Fact]
    public void A_started_timer_counts_from_the_third_cycle()
    {
        var cia = Stopped(10);
        cia.Write(0x0E, 0x01); // start
        Assert.Equal([10, 10, 9, 8], ReadEachCycle(cia, 4));
    }

    [Fact]
    public void Continuous_mode_reloads_at_the_underflow_and_never_shows_zero()
    {
        var cia = Stopped(3);
        cia.Write(0x0E, 0x01);
        // Two cycles of start delay, then 2 1, the underflow shows the reloaded 3, and the next count is skipped:
        // a period of latch + 1.
        Assert.Equal([3, 3, 2, 1, 3, 3, 2, 1, 3], ReadEachCycle(cia, 9));
    }

    [Fact]
    public void The_interrupt_comes_in_the_underflow_cycle_and_reading_icr_then_sees_it()
    {
        var cia = Stopped(3);
        cia.Write(0x0D, 0x81);
        cia.Write(0x0E, 0x01);
        var cycles = 0;
        while (!cia.Interrupt && cycles < 20)
        {
            cia.Clock();
            cycles++;
        }
        // Started in cycle 0: counts in 3, 4, 5 (3→2→1→0), underflow in cycle 5 = latch + 2.
        Assert.Equal(5, cycles);
        Assert.Equal(3, cia.Read(0x04)); // reloaded already
        Assert.Equal(0x81, cia.Read(0x0D));
        Assert.False(cia.Interrupt);
    }

    [Fact]
    public void A_force_load_lands_two_cycles_after_the_write()
    {
        var cia = Stopped(100);
        cia.Write(0x0E, 0x01);
        ReadEachCycle(cia, 10); // running, counter well below 100
        cia.Write(0x04, 50);
        cia.Write(0x05, 0);
        cia.Write(0x0E, 0x11);
        // The first cycle still counts the old value; then the latch, held one cycle, then counting on.
        Assert.Equal([50, 50, 49], ReadEachCycle(cia, 4)[1..]);
    }

    [Fact]
    public void One_shot_stops_at_the_underflow()
    {
        var cia = Stopped(2);
        cia.Write(0x0E, 0x09);
        ReadEachCycle(cia, 10);
        Assert.Equal(0, cia.Read(0x0E) & 0x01);
        Assert.Equal(2, cia.Read(0x04));
    }

    [Fact]
    public void Timer_b_counts_timer_a_underflows()
    {
        var cia = Stopped(1);
        cia.Write(0x06, 3);
        cia.Write(0x07, 0);
        cia.Clock();
        cia.Write(0x0F, 0x41); // count timer A underflows, start
        cia.Write(0x0E, 0x01);
        // A (period 2) underflows in cycles 3, 5 and 7; B counts each one cycle later, visible from the next.
        for (var i = 0; i < 9; i++) cia.Clock();
        Assert.Equal(0, cia.Read(0x06)); // 3 → 0, and 0 is visible when counting underflows
    }

    [Fact]
    public void The_serial_data_register_reads_back_what_was_written()
    {
        var cia = new Cia6526(ntsc: false);
        cia.Write(0x0C, 0x40);
        Assert.Equal(0x40, cia.Read(0x0C));
    }
}
