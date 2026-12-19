//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#if TD_READER_PARSER
using System.Text.Json;
#endif
using Telegram.Td.Api;

#nullable enable

namespace Telegram.Td
{
    public interface ClientResultHandler
    {
        void OnResult(Object result);

        // Files are the one place object identity pays - they arrive constantly during a download,
        // always for an id the app already holds - so whichever reader was generated hands them
        // back here to be deduped rather than parsing them into a new instance.
#if TD_READER_PARSER
        UpdateFile ParseUpdateFile(ref Utf8JsonReader reader);
        File ParseFile(ref Utf8JsonReader reader);
#endif
#if TD_POINTER_PARSER
        UpdateFile ParseUpdateFile(ref TdJsonReader reader);
        File ParseFile(ref TdJsonReader reader);
#endif
    }
}
