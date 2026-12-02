// 文件名：KeyboardTimeline.cs
// 文件功能：联动编辑键盘宏的按键、绝对时刻和相邻间隔。
// 文件用途：保存时重建可回放的按下和释放事件，兼容已有录制格式。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace MacroPad.Core
{
    public sealed class KeyboardTimeline
    {
        public const int MaxTimestamp = int.MaxValue;

        private sealed class Hold
        {
            internal readonly List<int> Rows = new List<int>();
            internal int ReleaseIndex = -1;
        }

        private sealed class ScheduledEvent
        {
            internal int Group;
            internal long Order;
            internal MacroEvent Entry;
        }

        private readonly List<MacroEvent> original;
        private readonly List<MacroEvent> presses = new List<MacroEvent>();
        private readonly List<int> sourceIndexes = new List<int>();
        private readonly List<Hold> holds = new List<Hold>();
        private bool edited;

        public int Count { get { return presses.Count; } }

        // 将按下和释放配对，长按自动重复仍各占一行，但共享原来的释放事件。
        public KeyboardTimeline(List<MacroEvent> events)
        {
            original = events;
            if (events == null)
                return;
            var active = new Dictionary<int, Hold>();
            for (int index = 0; index < events.Count; index++)
            {
                MacroEvent entry = events[index];
                Hold hold;
                int identity = entry.PressIdentity();
                if (entry.Kind == EventKind.KeyDown)
                {
                    if (!active.TryGetValue(identity, out hold))
                    {
                        hold = new Hold();
                        active.Add(identity, hold);
                        holds.Add(hold);
                    }
                    hold.Rows.Add(presses.Count);
                    presses.Add(new MacroEvent { At = entry.At, Kind = entry.Kind, Code = entry.Code, ScanCode = entry.ScanCode, Extended = entry.Extended });
                    sourceIndexes.Add(index);
                }
                else if (entry.Kind == EventKind.KeyUp && active.TryGetValue(identity, out hold))
                {
                    hold.ReleaseIndex = index;
                    active.Remove(identity);
                }
            }
        }

        // 提供指定行的按键和距首键时刻，供虚拟表格按需显示。
        public MacroEvent GetPress(int row)
        {
            return presses[row];
        }

        // 替换该行按键的虚拟键码和扫描码，后续重建时同步更新其释放键。
        public void SetKey(int row, MacroEvent key)
        {
            MacroEvent previous = presses[row];
            if (previous.PressIdentity() == key.PressIdentity())
                return;
            previous.Code = key.Code;
            previous.ScanCode = key.ScanCode;
            previous.Extended = key.Extended;
            edited = true;
        }

        // 统一保存绝对时刻。超过下一行时同步顺延后续行，保留原有间隔及按键顺序。
        public string SetTime(int row, long value, bool relative, bool validateOnly = false)
        {
            if (row == 0)
                return "首键时间固定为0毫秒。";
            if (value < 0 || value > MaxTimestamp)
                return "请输入有效的非负整数毫秒。";
            long previous = presses[row - 1].At;
            long next = relative ? previous + value : value;
            if (next < previous)
                return "距首键的时间不能早于上一键。";
            long delta = next - presses[row].At;
            bool shift = row + 1 < presses.Count && next > presses[row + 1].At;
            if (next > MaxTimestamp || (shift && presses[presses.Count - 1].At + delta > MaxTimestamp))
                return "修改后的按键时间超出可保存范围。";
            if (validateOnly)
                return null;
            presses[row].At = next;
            if (shift)
                for (int index = row + 1; index < presses.Count; index++)
                    presses[index].At += delta;
            edited |= delta != 0;
            return null;
        }

        // 重建按下和释放的时间线。相同物理键如果因编辑而重叠，先释放上一轮再按下。
        public List<MacroEvent> BuildEvents()
        {
            if (!edited)
                return original;
            var schedule = new List<ScheduledEvent>();
            foreach (Hold hold in holds)
            {
                int start = 0;
                for (int index = 1; index < hold.Rows.Count; index++)
                {
                    int row = hold.Rows[index];
                    if (presses[row].PressIdentity() == presses[hold.Rows[start]].PressIdentity())
                        continue;
                    ScheduleHold(schedule, hold, start, index - 1, presses[row].At, 2L * sourceIndexes[row] - 1);
                    start = index;
                }
                int end = hold.Rows.Count - 1;
                int lastRow = hold.Rows[end];
                long tail = hold.ReleaseIndex < 0 ? 0 : Math.Max(0, original[hold.ReleaseIndex].At - original[sourceIndexes[lastRow]].At);
                long releaseOrder = 2L * (hold.ReleaseIndex < 0 ? original.Count : hold.ReleaseIndex);
                ScheduleHold(schedule, hold, start, end, presses[lastRow].At + tail, releaseOrder);
            }

            var result = new List<MacroEvent>();
            var active = new Dictionary<int, ScheduledEvent>();
            foreach (ScheduledEvent scheduled in schedule.OrderBy(item => item.Entry.At).ThenBy(item => item.Order))
            {
                MacroEvent entry = scheduled.Entry;
                int identity = WinInput.KeyboardIdentity(entry);
                ScheduledEvent previous;
                active.TryGetValue(identity, out previous);
                if (entry.Kind == EventKind.KeyDown)
                {
                    if (previous != null && previous.Group != scheduled.Group)
                        result.Add(previous.Entry.Release(entry.At, Point.Empty));
                    active[identity] = scheduled;
                }
                else
                {
                    if (previous == null || previous.Group != scheduled.Group)
                        continue;
                    active.Remove(identity);
                }
                result.Add(entry);
            }
            return result;
        }

        // 把同一长按内的自动重复安排在同组，改键后每个子组独立释放。
        private void ScheduleHold(List<ScheduledEvent> schedule, Hold hold, int start, int end, long releaseAt, long releaseOrder)
        {
            int firstRow = hold.Rows[start];
            for (int index = start; index <= end; index++)
            {
                int row = hold.Rows[index];
                schedule.Add(new ScheduledEvent { Group = firstRow, Order = 2L * sourceIndexes[row], Entry = presses[row] });
            }
            schedule.Add(new ScheduledEvent
            {
                Group = firstRow, Order = releaseOrder, Entry = presses[firstRow].Release(releaseAt, Point.Empty)
            });
        }
    }
}
