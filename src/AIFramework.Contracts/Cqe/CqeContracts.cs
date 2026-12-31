#nullable enable
using System;

namespace AIFramework.Contracts.Cqe
{
    /// <summary>显式变更意图的标记接口。实现方必须是 <c>readonly struct</c>，避免发送时装箱。</summary>
    public interface ICommand
    {
    }

    /// <summary>只读查询的标记接口，禁止带写副作用。</summary>
    public interface IQuery<TResult>
    {
    }

    /// <summary>已发生事实的标记接口，发出方不得假设订阅方存在。</summary>
    public interface IEvent
    {
    }

    /// <summary>命令处理器：同一消息类型在同一总线实例上只允许一个实现。</summary>
    public interface ICommandHandler<TCommand>
        where TCommand : struct, ICommand
    {
        void Handle(in TCommand command);
    }

    /// <summary>查询处理器：只读，禁止修改状态。</summary>
    public interface IQueryHandler<TQuery, TResult>
        where TQuery : struct, IQuery<TResult>
    {
        TResult Handle(in TQuery query);
    }

    /// <summary>事件处理器：同一事件类型允许 0..N 个订阅者。</summary>
    public interface IEventHandler<TEvent>
        where TEvent : struct, IEvent
    {
        void Handle(in TEvent evt);
    }

    /// <summary>
    /// CQE 总线。签名固定为泛型 + <c>in</c> 只读引用，禁止出现 <c>Send(ICommand)</c> 这类接口参数写法（会让 struct 消息装箱）。
    /// </summary>
    public interface ICqeBus
    {
        /// <summary>发送命令。该消息类型未注册处理器时抛 <see cref="InvalidOperationException"/>。</summary>
        void Send<TCommand>(in TCommand command)
            where TCommand : struct, ICommand;

        /// <summary>执行查询。该消息类型未注册处理器时抛 <see cref="InvalidOperationException"/>。</summary>
        TResult Query<TQuery, TResult>(in TQuery query)
            where TQuery : struct, IQuery<TResult>;

        /// <summary>广播事件。零订阅者时静默成功。</summary>
        void Publish<TEvent>(in TEvent evt)
            where TEvent : struct, IEvent;

        /// <summary>注册命令处理器。同一消息类型重复注册抛 <see cref="InvalidOperationException"/>。</summary>
        void RegisterCommandHandler<TCommand>(ICommandHandler<TCommand> handler)
            where TCommand : struct, ICommand;

        /// <summary>注册查询处理器。同一消息类型重复注册抛 <see cref="InvalidOperationException"/>。</summary>
        void RegisterQueryHandler<TQuery, TResult>(IQueryHandler<TQuery, TResult> handler)
            where TQuery : struct, IQuery<TResult>;

        /// <summary>注销命令处理器；未注册时安全返回。</summary>
        void UnregisterCommandHandler<TCommand>()
            where TCommand : struct, ICommand;

        /// <summary>注销查询处理器；未注册时安全返回。</summary>
        void UnregisterQueryHandler<TQuery, TResult>()
            where TQuery : struct, IQuery<TResult>;

        /// <summary>订阅事件。允许多个订阅者，按注册顺序回调。</summary>
        void Subscribe<TEvent>(IEventHandler<TEvent> handler)
            where TEvent : struct, IEvent;

        /// <summary>取消订阅指定事件处理器；若同一实例重复订阅多次，移除最早匹配的一次。未找到返回 <c>false</c>。</summary>
        bool Unsubscribe<TEvent>(IEventHandler<TEvent> handler)
            where TEvent : struct, IEvent;
    }

    /// <summary>
    /// 零分配值类型订阅令牌：用于动态 UI 或临时对象在销毁时通过 <see cref="Dispose"/> 幂等退订。
    /// </summary>
    public struct CqeEventSubscription<TEvent> : IDisposable
        where TEvent : struct, IEvent
    {
        private ICqeBus? _bus;
        private IEventHandler<TEvent>? _handler;

        /// <summary>绑定总线与事件处理器构造令牌（构造前须已调用或由 <see cref="CqeSubscription.Subscribe{TEvent}"/> 订阅）。</summary>
        public CqeEventSubscription(ICqeBus bus, IEventHandler<TEvent> handler)
        {
            _bus = bus ?? throw new ArgumentNullException(nameof(bus));
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        /// <summary>令牌是否仍处于激活状态（尚未释放）。</summary>
        public bool IsActive
        {
            get { return _bus != null && _handler != null; }
        }

        /// <summary>幂等退订：首次调用向总线退订并清空引用，后续重复调用为空操作。</summary>
        public void Dispose()
        {
            ICqeBus? bus = _bus;
            IEventHandler<TEvent>? handler = _handler;
            _bus = null;
            _handler = null;

            if (bus != null && handler != null)
            {
                bus.Unsubscribe(handler);
            }
        }
    }

    /// <summary><see cref="ICqeBus"/> 订阅令牌便捷入口。</summary>
    public static class CqeSubscription
    {
        /// <summary>订阅事件并返回可释放的零分配值类型令牌。</summary>
        public static CqeEventSubscription<TEvent> Subscribe<TEvent>(
            ICqeBus bus,
            IEventHandler<TEvent> handler)
            where TEvent : struct, IEvent
        {
            if (bus == null)
            {
                throw new ArgumentNullException(nameof(bus));
            }

            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            bus.Subscribe(handler);
            return new CqeEventSubscription<TEvent>(bus, handler);
        }
    }
}
