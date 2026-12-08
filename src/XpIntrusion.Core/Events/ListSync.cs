using System;
using System.Collections.Generic;

namespace XpIntrusion.Core.Events
{
    /// <summary>
    /// Brings a list that is on screen in step with what it should now show, by putting in and taking
    /// out only the lines that differ. A line that stays is left exactly as it is, so nothing is drawn
    /// again that has not changed. Emptying the list and filling it again would draw every line anew
    /// each time one event arrives, which shows as a flicker.
    /// </summary>
    public static class ListSync
    {
        /// <param name="list">The list on screen. Changed in place.</param>
        /// <param name="wanted">What it should show, in order.</param>
        /// <param name="same">Whether a line on screen already shows this.</param>
        /// <param name="make">Makes the line for something that is not on screen yet.</param>
        /// <returns>How many lines were put in or taken out. Zero when the list already showed it.</returns>
        public static int Apply<TLine, TWanted>(IList<TLine> list, IReadOnlyList<TWanted> wanted, Func<TLine, TWanted, bool> same, Func<TWanted, TLine> make)
        {
            if (list is null) throw new ArgumentNullException(nameof(list));
            if (wanted is null) throw new ArgumentNullException(nameof(wanted));
            if (same is null) throw new ArgumentNullException(nameof(same));
            if (make is null) throw new ArgumentNullException(nameof(make));

            int changes = 0;
            for (int i = 0; i < wanted.Count; i++)
            {
                TWanted want = wanted[i];
                if (i < list.Count && same(list[i], want)) continue;

                // Is its line further down? Then the lines standing before it have gone.
                int found = -1;
                for (int j = i + 1; j < list.Count; j++)
                {
                    if (!same(list[j], want)) continue;
                    found = j;
                    break;
                }

                if (found < 0)
                {
                    list.Insert(i, make(want));
                    changes++;
                    continue;
                }

                for (int k = found - 1; k >= i; k--)
                {
                    list.RemoveAt(k);
                    changes++;
                }
            }

            while (list.Count > wanted.Count)
            {
                list.RemoveAt(list.Count - 1);
                changes++;
            }

            return changes;
        }
    }
}
