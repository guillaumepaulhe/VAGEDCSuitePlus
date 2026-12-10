using System;

namespace BitFab.KW1281Test.Logging
{
    /// <summary>
    /// Default log (no --debug): console only, no KW1281Test.log. Drops the file-only trace and
    /// the protocol chatter (start-up banner, port opening, wake-up, block traffic, raw bytes,
    /// stack traces), which only matter when debugging a link problem: run with --debug to get
    /// them back, on screen and in KW1281Test.log. Status, progress and error lines stay.
    /// </summary>
    internal class QuietLog : ILog
    {
        static readonly string[] TracePrefixes =
        {
            "Version ", "Command Line:", "OSVersion:", ".NET Version:", "Culture:", "Opening ", "Setting FTDI",
            "Sending wakeup", "Retrying wakeup", "Reading sync byte", "SEND ", "Received:", "  RX:", "  TX:",
            "Sent:", "Dropped before request:", "Block:", "Blocks received:", "Partial block:", "Read timeout:",
            "Write timeout:", "KW Version:", "Done!", "Unhandled exception:", "Erasing sector at",
            // EDC15 flash read / write steps: the suite shows its own summary and a progress bar
            "Keyword Lsb", "Keyword Msb", "Protocol is KW", "Requesting security access",
            "Sending flash loader", "Loader running", "Sector-erase loader running",
            "Checking sector checksums", "Reprogramming original", "Skipped ",
            "Turbo link check: reading back", "Turbo link check passed", "Verifying written sectors",
            "Loader closed", "Reading EDC15 flash to", "Writing EDC15 flash from", "Unexpected sync byte",
            "Skipping the KW1281 handshake",
        };

        static bool IsTrace(string message)
        {
            foreach (var p in TracePrefixes)
            {
                if (message.StartsWith(p, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            // "Sector 3 (0x30000-0x40000): unchanged / differs ...", "Sector 3 ...: ECU checksum ..."
            // (the "Writing N of 11 sector(s)" line sums them up)
            if (message.StartsWith("Sector ", StringComparison.Ordinal)
                && (message.Contains("ECU checksum") || message.Contains("unchanged") || message.Contains("differs")))
            {
                return true;
            }
            // "Sending ReadIdent block", "Sending EndCommunication block", ...
            return message.StartsWith("Sending ", StringComparison.Ordinal)
                && (message.EndsWith(" block", StringComparison.Ordinal) || message.Contains(" block ("));
        }

        public void Write(string message, LogDest dest)
        {
            if (dest != LogDest.File && !IsTrace(message))
            {
                Console.Write(message);
            }
        }

        public void WriteLine(LogDest dest)
        {
            if (dest != LogDest.File)
            {
                Console.WriteLine();
            }
        }

        public void WriteLine(string message, LogDest dest)
        {
            if (dest != LogDest.File && !IsTrace(message))
            {
                Console.WriteLine(message);
            }
        }

        public void Close()
        {
        }

        public void Dispose()
        {
        }
    }
}
