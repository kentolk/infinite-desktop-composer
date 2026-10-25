using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Input;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Tests;

public sealed class InputTimestampTests
{
    [Fact]
    public void Captured_timestamps_reach_begin_move_and_end_without_replacement()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);

        Assert.True(router.HandlePointer(PointerInputKind.MiddleDown, new(10, 20), 1234.25));
        Assert.False(router.HandlePointer(PointerInputKind.Move, new(30, 40), 1241.75));
        Assert.True(router.HandlePointer(PointerInputKind.MiddleUp, new(50, 60), 1255.5));

        var begin = Assert.IsType<BeginPan>(sink.Commands[0]);
        var move = Assert.IsType<MovePan>(sink.Commands[1]);
        var end = Assert.IsType<EndPan>(sink.Commands[2]);
        Assert.Equal(1234.25, begin.TimestampMilliseconds);
        Assert.Equal(1241.75, move.TimestampMilliseconds);
        Assert.Equal(1255.5, end.TimestampMilliseconds);
        Assert.Equal(begin.GestureId, move.GestureId);
        Assert.Equal(begin.GestureId, end.GestureId);
        Assert.Equal(new ScreenPoint(50, 60), end.Pointer);
    }

    [Fact]
    public void Legacy_pointer_calls_keep_pan_commands_untimed()
    {
        var sink = new RecordingSink();
        var router = Ready(sink);

        router.HandlePointer(PointerInputKind.MiddleDown, new(10, 20));
        router.HandlePointer(PointerInputKind.Move, new(30, 40));
        router.HandlePointer(PointerInputKind.MiddleUp, new(50, 60));

        Assert.Null(Assert.IsType<BeginPan>(sink.Commands[0]).TimestampMilliseconds);
        Assert.Null(Assert.IsType<MovePan>(sink.Commands[1]).TimestampMilliseconds);
        Assert.Null(Assert.IsType<EndPan>(sink.Commands[2]).TimestampMilliseconds);
        Assert.Null(new BeginPan(Guid.NewGuid(), new(0, 0)).TimestampMilliseconds);
        Assert.Null(new MovePan(Guid.NewGuid(), new(0, 0)).TimestampMilliseconds);
        Assert.Null(new EndPan(Guid.NewGuid(), new(0, 0)).TimestampMilliseconds);
    }

    private static PointerGestureRouter Ready(RecordingSink sink)
    {
        var router = new PointerGestureRouter(sink);
        router.Initialize([], false);
        router.HandleKey(0xA4, true);
        return router;
    }

    private sealed class RecordingSink : IComposerCommandSink
    {
        public List<ComposerCommand> Commands { get; } = [];
        public bool TryPost(ComposerCommand command) { Commands.Add(command); return true; }
        public void RequestCancel(InputCancelReason reason) { }
        public void RequestRecovery() { }
    }
}
