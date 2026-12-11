using System;
using System.IO;

namespace BitFab.KW1281Test.Logging
{
    internal class FileLog : ILog
    {
        private readonly StreamWriter _writer;

        // Every file line starts with the seconds since the start of the run, so the time each
        // step of a flash read/write takes can be read straight from KW1281Test.log.
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private bool _lineStart = true;

        private void Stamp()
        {
            if (_lineStart)
            {
                _writer.Write($"[{_clock.Elapsed.TotalSeconds,8:0.000}] ");
                _lineStart = false;
            }
        }

        public FileLog(string filename, bool append = true)
        {
            _writer = new StreamWriter(filename, append);
        }

        public void WriteLine(string message, LogDest dest)
        {
            if (dest != LogDest.File)
            {
                Console.WriteLine(message);
            }
            if (dest != LogDest.Console)
            {
                Stamp();
                _writer.WriteLine(message);
                _lineStart = true;
            }
        }

        public void WriteLine(LogDest dest)
        {
            if (dest != LogDest.File)
            {
                Console.WriteLine();
            }
            if (dest != LogDest.Console)
            {
                Stamp();
                _writer.WriteLine();
                _lineStart = true;
            }
        }

        public void Write(string message, LogDest dest)
        {
            if (dest != LogDest.File)
            {
                Console.Write(message);
            }
            if (dest != LogDest.Console)
            {
                Stamp();
                _writer.Write(message);
            }
        }

        public void Close()
        {
            _writer.Close();
        }

        public void Dispose()
        {
            Close();
        }
    }
}
