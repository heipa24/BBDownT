using System;
using System.Threading;

namespace BBDownT.Core.Util;

/// <summary>
/// 调用级取消源。Core 不认识上层的中断闸门（依赖方向是上层→Core），
/// 于是由宿主在启动时接一个 provider 进来，网络发送与退避只需读 <see cref="Token"/>。
///
/// 默认 provider 永远返回 <see cref="CancellationToken.None"/>：没接线时行为与不传 token 一致，
/// 现有单测因此不受影响。
/// </summary>
public static class CallCancel
{
    public static Func<CancellationToken> Provider { get; set; } = static () => default;

    public static CancellationToken Token => Provider();
}
