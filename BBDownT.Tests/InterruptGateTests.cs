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

    [Fact]
    public void ANestedOwnerSharesTheOuterToken()
    {
        var outer = InterruptGate.Begin();
        try
        {
            var nested = InterruptGate.Begin();
            try
            {
                // ud 里再进 --apply-metadata: 内层必须用同一个 token, 否则外层在跑的活儿没人能取消
                Assert.Equal(outer, nested);
                Assert.Equal(outer, InterruptGate.Current);
                InterruptGate.RequestStop();
                Assert.True(nested.IsCancellationRequested);
            }
            finally
            {
                InterruptGate.End();
            }
            // 内层收工只减一层: 外层闸门还开着
            Assert.Equal(outer, InterruptGate.Current);
        }
        finally
        {
            InterruptGate.End();
        }
        Assert.False(InterruptGate.Current.CanBeCanceled);
    }

    [Fact]
    public void ANestedOpenDoesNotClearThePreviousPress()
    {
        InterruptGate.Begin();
        try
        {
            InterruptGate.RequestStop();
            InterruptGate.Begin();
            try
            {
                // "用户按过 Ctrl+C"是进程级事实, 内层开闸不能把它抹掉, 否则顶层会当成故障退 1
                Assert.True(InterruptGate.WasRequested);
            }
            finally
            {
                InterruptGate.End();
            }
        }
        finally
        {
            InterruptGate.End();
        }
    }

    [Fact]
    public void CurrentIsNoneWhenNobodyOpenedTheGate()
    {
        Assert.False(InterruptGate.Current.CanBeCanceled);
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
