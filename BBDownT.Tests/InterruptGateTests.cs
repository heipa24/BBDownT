using System;
using System.Reflection;
using System.Threading;
using Xunit;

namespace BBDownT.Tests;

public class InterruptGateTests
{
    private static ConsoleCancelEventArgs KeyPress() =>
        (ConsoleCancelEventArgs)typeof(ConsoleCancelEventArgs)
            .GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                null, new[] { typeof(ConsoleSpecialKey) }, null)!
            .Invoke(new object[] { ConsoleSpecialKey.ControlC });

    [Fact]
    public void WithoutAGateOwnerCtrlCIsNotTakenOver()
    {
        // Begin/End 成对走一遍: WasRequested 只在新一轮 Begin 时清零, 别留上轮的痕迹
        InterruptGate.Begin();
        InterruptGate.End();

        var e = KeyPress();
        Assert.False(InterruptGate.DeferToOwner(e));
        Assert.False(e.Cancel);
        Assert.False(InterruptGate.WasRequested);
    }

    [Fact]
    public void TheFirstCtrlCBelongsToTheOwnerAndAsksItToStop()
    {
        using var owner = GateOpened();

        var e = KeyPress();
        Assert.True(InterruptGate.DeferToOwner(e));
        Assert.True(e.Cancel);
        Assert.True(InterruptGate.WasRequested);
    }

    [Fact]
    public void TheSecondCtrlCFallsBackToTheHardExit()
    {
        using var owner = GateOpened();
        Assert.True(InterruptGate.DeferToOwner(KeyPress()));

        var e = KeyPress();
        Assert.False(InterruptGate.DeferToOwner(e));
        Assert.False(e.Cancel);
    }

    [Fact]
    public void TheTokenReachesWorkersWhenTheOwnerIsCancelled()
    {
        var token = InterruptGate.Begin();
        try
        {
            Assert.False(token.IsCancellationRequested);
            InterruptGate.RequestStop();
            Assert.True(token.IsCancellationRequested);
        }
        finally
        {
            InterruptGate.End();
        }
    }

    [Fact]
    public void RequestingAStopMarksTheInterruptAsUserInitiated()
    {
        InterruptGate.Begin();
        try
        {
            InterruptGate.RequestStop();
            Assert.True(InterruptGate.WasRequested);
        }
        finally
        {
            InterruptGate.End();
        }
    }

    [Fact]
    public void RestartingTheGateClearsThePreviousPress()
    {
        InterruptGate.Begin();
        InterruptGate.RequestStop();
        InterruptGate.End();

        InterruptGate.Begin();
        try
        {
            Assert.False(InterruptGate.WasRequested);
            // 上一轮的第二次按键规则不该残留: 新一轮的第一次仍然被接管
            Assert.True(InterruptGate.DeferToOwner(KeyPress()));
        }
        finally
        {
            InterruptGate.End();
        }
    }

    private static IDisposable GateOpened()
    {
        InterruptGate.Begin();
        return new Gate();
    }

    private sealed class Gate : IDisposable
    {
        public void Dispose() => InterruptGate.End();
    }
}
