//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Collections;

namespace Telegram.Views.Supergroups
{
    public readonly struct MemberPage
    {
        public MemberPage(IReadOnlyList<Td.Api.Object> members, bool hasMore)
        {
            Members = members;
            HasMore = hasMore;
        }

        public IReadOnlyList<Td.Api.Object> Members { get; }

        public bool HasMore { get; }
    }

    // Members of any kind, a page at a time. The loader gets how many are listed already.
    public sealed partial class MemberSource : IncrementalCollection<Td.Api.Object>
    {
        private readonly Func<Td.Api.Object, long> _key;
        private readonly Func<int, Task<MemberPage>> _load;

        public MemberSource(Func<Td.Api.Object, long> key, Func<int, Task<MemberPage>> load)
        {
            _key = key;
            _load = load;
        }

        protected override async Task<IncrementalLoadResult> OnLoadMoreItemsAsync(uint count)
        {
            var page = await _load(Count);
            if (page.Members == null)
            {
                return default;
            }

            // One that an update has put on the list comes again with its own page.
            var listed = new HashSet<long>();
            var added = 0u;

            foreach (var member in this)
            {
                listed.Add(_key(member));
            }

            foreach (var member in page.Members)
            {
                if (listed.Add(_key(member)))
                {
                    Add(member);
                    added++;
                }
            }

            return new IncrementalLoadResult(added, page.HasMore);
        }
    }
}
