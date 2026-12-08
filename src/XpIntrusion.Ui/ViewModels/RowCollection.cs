using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace XpIntrusion.Ui.ViewModels
{
    /// <summary>
    /// The lines of a long list, brought in step with what it should show in as few steps as possible.
    /// A few lines put in or taken out (an alarm opens one panel) are told one by one, so the list keeps
    /// its place; many at once (a filter that shows thousands of lines) are told as one change, which a
    /// virtualized list answers by drawing only the lines in view.
    /// </summary>
    public sealed class RowCollection<T> : ObservableCollection<T>
    {
        /// <summary>More lines than this put in or taken out at once are told as one change.</summary>
        public const int MostSteps = 48;

        /// <summary>
        /// Makes the list hold <paramref name="wanted"/>, in order, keeping the lines it already holds where
        /// they are still wanted. Lines are told apart by <paramref name="key"/>. Returns how many lines
        /// were put in or taken out, or -1 when the whole list was replaced in one go.
        /// </summary>
        public int Become(IReadOnlyList<T> wanted, Func<T, string> key)
        {
            if (wanted is null) throw new ArgumentNullException(nameof(wanted));
            if (key is null) throw new ArgumentNullException(nameof(key));

            // What stays the same at the start and at the end: usually all but a short run in the middle.
            bool Same(T a, T b) => ReferenceEquals(a, b) || key(a) == key(b);

            int start = 0;
            while (start < Count && start < wanted.Count && Same(this[start], wanted[start])) start++;

            int end = 0;
            while (end < Count - start && end < wanted.Count - start && Same(this[Count - 1 - end], wanted[wanted.Count - 1 - end])) end++;

            int removed = Count - start - end;
            int added = wanted.Count - start - end;

            // A long stretch differs between the first and last change, which is what two changes far apart
            // look like (two panels opening at once). It is walked, keeping what stays, as long as that takes
            // few steps; otherwise the whole list is replaced in one go.
            List<(Step Step, int At, T Line)>? plan = null;
            if (removed + added > MostSteps)
            {
                plan = Plan(start, Count - end, wanted, wanted.Count - end, key);
                if (plan == null)
                {
                    ReplaceAll(wanted);
                    return -1;
                }
            }

            // Lines kept at the start and end may still be new objects for the same thing.
            for (int i = 0; i < start; i++)
            {
                if (!ReferenceEquals(this[i], wanted[i])) this[i] = wanted[i];
            }

            for (int i = 0; i < end; i++)
            {
                int at = Count - 1 - i, from = wanted.Count - 1 - i;
                if (!ReferenceEquals(this[at], wanted[from])) this[at] = wanted[from];
            }

            if (plan == null)
            {
                for (int i = 0; i < removed; i++) RemoveAt(start);
                for (int i = 0; i < added; i++) Insert(start + i, wanted[start + i]);
                return removed + added;
            }

            int steps = 0;
            foreach ((Step step, int at, T line) in plan)
            {
                if (step == Step.Remove) RemoveAt(at);
                else if (step == Step.Insert) Insert(at, line);
                else this[at] = line;
                if (step != Step.Replace) steps++;
            }

            return steps;
        }

        private enum Step
        {
            Remove,
            Insert,
            Replace,
        }

        /// <summary>
        /// The steps that turn lines [<paramref name="from"/>, <paramref name="to"/>) into wanted lines
        /// [<paramref name="from"/>, <paramref name="wantedTo"/>), each at its place in the list as it is
        /// then. Null when that takes more than <see cref="MostSteps"/> or a line has moved.
        /// </summary>
        private List<(Step, int, T)>? Plan(int from, int to, IReadOnlyList<T> wanted, int wantedTo, Func<T, string> key)
        {
            var have = new HashSet<string>(StringComparer.Ordinal);
            for (int i = from; i < to; i++) have.Add(key(this[i]));
            var want = new HashSet<string>(StringComparer.Ordinal);
            for (int j = from; j < wantedTo; j++) want.Add(key(wanted[j]));

            var plan = new List<(Step, int, T)>();
            int steps = 0;
            int a = from, b = from, at = from;
            while (a < to || b < wantedTo)
            {
                if (a < to && b < wantedTo && (ReferenceEquals(this[a], wanted[b]) || key(this[a]) == key(wanted[b])))
                {
                    if (!ReferenceEquals(this[a], wanted[b])) plan.Add((Step.Replace, at, wanted[b]));
                    a++;
                    b++;
                    at++;
                    continue;
                }

                if (a < to && !want.Contains(key(this[a])))
                {
                    plan.Add((Step.Remove, at, default!));
                    a++;
                }
                else if (b < wantedTo && !have.Contains(key(wanted[b])))
                {
                    plan.Add((Step.Insert, at, wanted[b]));
                    b++;
                    at++;
                }
                else
                {
                    return null;
                }

                if (++steps > MostSteps) return null;
            }

            return plan;
        }

        /// <summary>Replaces every line, telling it as one change.</summary>
        public void ReplaceAll(IEnumerable<T> lines)
        {
            Items.Clear();
            foreach (T line in lines) Items.Add(line);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
