using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace RecursiveAI.OneEcma.TsConformance;

/// <summary>Feeds jobs to worker processes and turns a dead or silent worker into a result for the job it held.</summary>
internal sealed class Pool(TimeSpan timeout, long heapLimit)
{
    public List<TestResult> Run(IReadOnlyList<Job> jobs, int workers)
    {
        var queue = new ConcurrentQueue<Job>(jobs);
        var results = new ConcurrentBag<TestResult>();
        var threads = Enumerable.Range(0, workers).Select(_ => new Thread(() =>
        {
            Child? child = null;
            while (queue.TryDequeue(out var job))
            {
                child ??= new Child(heapLimit);
                var (result, alive) = child.Run(job, timeout);
                results.Add(result);
                if (!alive || child.Grown)
                {
                    child.Dispose();
                    child = null;
                }
            }

            child?.Dispose();
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        return results.OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
    }

    private sealed class Child : IDisposable
    {
        private readonly Process _process;
        private readonly BlockingCollection<string> _lines = [];
        private readonly List<string> _errors = [];
        private readonly long _heapLimit;

        public Child(long heapLimit)
        {
            _heapLimit = heapLimit;
            var start = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath!,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (System.IO.Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
            {
                start.ArgumentList.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "oneecma-ts-conformance.dll"));
            }

            start.ArgumentList.Add("--worker");
            start.Environment["DOTNET_GCHeapHardLimit"] = "0x" + heapLimit.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
            _process = Process.Start(start)!;
            _process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null)
                {
                    _lines.CompleteAdding();
                }
                else
                {
                    _lines.Add(e.Data);
                }
            };
            _process.ErrorDataReceived += (_, e) =>
            {
                // A stack overflow prints every frame; the first ones name the recursion.
                lock (_errors)
                {
                    if (e.Data is not null && _errors.Count < 200)
                    {
                        _errors.Add(e.Data);
                    }
                }
            };
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        // Recycled so that one test's garbage does not decide whether a later one fits.
        public bool Grown
        {
            get
            {
                _process.Refresh();
                return !_process.HasExited && _process.WorkingSet64 > _heapLimit / 2;
            }
        }

        public (TestResult Result, bool Alive) Run(Job job, TimeSpan timeout)
        {
            _process.StandardInput.WriteLine(JsonSerializer.Serialize(job, Json.Default.Job));
            _process.StandardInput.Flush();
            string stage = "load";
            var clock = Stopwatch.StartNew();
            while (true)
            {
                var left = timeout - clock.Elapsed;
                if (left > TimeSpan.Zero && _lines.TryTake(out var line, left))
                {
                    if (line.StartsWith('@'))
                    {
                        stage = line[1..];
                        continue;
                    }

                    return (JsonSerializer.Deserialize(line, Json.Default.TestResult)!, true);
                }

                var result = new TestResult { Id = job.Id };
                if (_lines.IsCompleted)
                {
                    _process.WaitForExit();
                    lock (_errors)
                    {
                        bool overflow = _errors.Any(l => l.Contains("Stack overflow", StringComparison.Ordinal) || l.Contains("Stack Overflow", StringComparison.Ordinal));
                        var frames = _errors.Select(l => l.Trim()).Where(l => l.StartsWith("at ", StringComparison.Ordinal) && l.Contains("OneEcma.", StringComparison.Ordinal)).ToList();
                        string type = frames.Select(TypeOf).GroupBy(t => t).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key ?? "";
                        Worker.Fail(result, "crash", stage, overflow ? "stack overflow in " + type : $"process exited with {_process.ExitCode} {type}");
                    }
                }
                else
                {
                    Worker.Fail(result, "hang", stage, $"no result in {timeout.TotalSeconds:0} s");
                }

                return (result, false);
            }
        }

        // "at Namespace.Type.Method(...)" to "Namespace.Type".
        private static string TypeOf(string frame)
        {
            string name = frame[3..];
            int paren = name.IndexOf('(', StringComparison.Ordinal);
            name = paren < 0 ? name : name[..paren];
            int dot = name.LastIndexOf('.');
            return dot < 0 ? name : name[..dot];
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                _process.Kill();
                _process.WaitForExit();
            }

            _process.Dispose();
            _lines.Dispose();
        }
    }
}
