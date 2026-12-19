using Files.RightDrag.Spike;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS: {name}");
    checks++;
}

var gesture = new RightDragGesture();
Check(!gesture.Arm(1, 0, 0, false, true), "left and mixed-button input rejected");
Check(!gesture.Arm(1, 0, 0, true, false), "disabled target rejected");
Check(gesture.Arm(1, 0, 0, true, true), "right press arms");
Check(!gesture.TryStartDrag(1, 2, 2, true, 4, 4), "small motion not a drag");
Check(!gesture.Release(1), "normal click remains normal");
Check(gesture.Arm(1, 0, 0, true, true), "can arm after click");
Check(!gesture.TryStartDrag(2, 10, 10, true, 4, 4), "other pointer ignored");
Check(gesture.TryStartDrag(1, 4, 0, true, 4, 4), "threshold starts drag");
Check(!gesture.TryStartDrag(1, 10, 10, true, 4, 4), "duplicate drag start rejected");
Check(gesture.Release(1), "drag release identified");
Check(gesture.Arm(1, 0, 0, true, true), "can arm after drag");
Check(!gesture.TryStartDrag(1, 10, 10, false, 4, 4), "no start after button release");
Check(gesture.Arm(1, 0, 0, true, true), "lost button clears state");
gesture.Reset();
Check(!gesture.TryStartDrag(1, 10, 10, true, 4, 4), "capture loss or unload clears state");

int calls = 0;
DropEffect action = DropEffect.None;
Task Execute(DropEffect effect) { calls++; action = effect; return Task.CompletedTask; }
var choice = new DropChoice(DropEffect.Copy | DropEffect.Move);
Check(!await choice.TryExecuteAsync(DropEffect.None, Execute) && calls == 0, "None never executes");
Check(!await choice.TryExecuteAsync(DropEffect.Copy | DropEffect.Move, Execute) && calls == 0, "combined flags never execute");
Check(!await choice.TryExecuteAsync(DropEffect.Link, Execute) && calls == 0, "unavailable effect never executes");
Check(await choice.TryExecuteAsync(DropEffect.Move, Execute) && calls == 1 && action == DropEffect.Move, "exactly chosen effect executes");
Check(!await choice.TryExecuteAsync(DropEffect.Copy, Execute) && calls == 1, "one-shot command");
var cancelled = new DropChoice(DropEffect.Copy);
cancelled.Cancel();
Check(!await cancelled.TryExecuteAsync(DropEffect.Copy, Execute) && calls == 1, "dismissed chooser never executes");
var failed = new DropChoice(DropEffect.Copy);
try { await failed.TryExecuteAsync(DropEffect.Copy, _ => throw new IOException("test")); }
catch (IOException) { }
Check(!await failed.TryExecuteAsync(DropEffect.Copy, Execute) && calls == 1, "operation failure cannot trigger second operation");
var race = new DropChoice(DropEffect.Copy | DropEffect.Move);
int raceCalls = 0;
var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
async Task SlowExecute(DropEffect _) { Interlocked.Increment(ref raceCalls); await release.Task; }
var first = race.TryExecuteAsync(DropEffect.Copy, SlowExecute);
var second = race.TryExecuteAsync(DropEffect.Move, SlowExecute);
release.SetResult();
Check(await first && !await second && raceCalls == 1, "concurrent menu commands execute only once");
Console.WriteLine($"{checks} checks passed. No filesystem operations performed.");
