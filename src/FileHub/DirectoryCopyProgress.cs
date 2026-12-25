using System;

namespace FileHub
{
    /// <summary>
    /// Turns the reports of the files of a directory copy into reports about
    /// the whole directory. It is handed to each file copy as that file's
    /// progress sink, and told when the file is done; entries copied without
    /// reports of their own are added with <see cref="Advance"/>.
    /// </summary>
    internal sealed class DirectoryCopyProgress : IProgress<TransferStatus>
    {
        private readonly object _gate = new object();
        private readonly IProgress<TransferStatus> _sink;
        private readonly long _total;

        // Bytes of the entries already copied, and what the entry being copied
        // has reported so far.
        private long _finished;
        private long _current;
        private bool _currentReported;

        private long _lastTransferred = -1;
        private long _lastTotal = -1;

        public DirectoryCopyProgress(IProgress<TransferStatus> sink, long total)
        {
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _total = Math.Max(total, 0);
        }

        /// <summary>A report of the file being copied.</summary>
        public void Report(TransferStatus value)
        {
            lock (_gate)
            {
                _currentReported = true;
                // A file's count only grows; a late report must not take the
                // directory's count back.
                if (value.BytesTransferred > _current)
                    _current = value.BytesTransferred;
                Publish(_finished + _current, _total);
            }
        }

        /// <summary>
        /// The file handed this sink has been copied. Its own reports give its
        /// size; a copy that made none is counted by the file's length.
        /// </summary>
        public void FileDone(FileEntry file)
        {
            bool reported;
            long current;
            lock (_gate)
            {
                reported = _currentReported;
                current = _current;
            }

            // Outside the lock: the length of a remote file may be a request.
            Advance(reported ? current : file.Length);
        }

        /// <summary>An entry of <paramref name="bytes"/> bytes has been copied.</summary>
        public void Advance(long bytes)
        {
            lock (_gate)
            {
                _finished += Math.Max(bytes, 0);
                _current = 0;
                _currentReported = false;
                Publish(_finished, _total);
            }
        }

        /// <summary>
        /// The copy is over: the last report has the two numbers equal, also
        /// when the directory changed size while it was being copied.
        /// </summary>
        public void Complete()
        {
            lock (_gate)
                Publish(_finished, _finished);
        }

        // Called under the lock, so the sink sees the reports in order.
        private void Publish(long transferred, long total)
        {
            if (total < transferred)
                total = transferred;
            if (transferred == _lastTransferred && total == _lastTotal)
                return;

            _lastTransferred = transferred;
            _lastTotal = total;
            _sink.Report(new TransferStatus(transferred, total));
        }
    }
}
