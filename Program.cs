using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MatMul;

internal static class Program
{
    private static readonly int[] Sizes = { 1000, 1500, 2500 };
    private static readonly int[] ThreadCounts = { 1, 2, 3, 4, 5, 6, 8, 10, 12, 24, 48, 96 };
    private const int Trials = 5;
    private static readonly string ResultsDir = Path.Combine(AppContext.BaseDirectory, "results");

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length > 0 && args[0] == "generator")
            {
                GeneratorMode(args);
                return 0;
            }
            Directory.CreateDirectory(ResultsDir);
            while (true)
            {
                Console.WriteLine("\n=== МНОГОПОТОЧНОЕ УМНОЖЕНИЕ МАТРИЦ ===");
                Console.WriteLine("1. Benchmark обычных матриц (1000, 1500, 2500)");
                Console.WriteLine("2. Benchmark нижнетреугольных матриц (500, 750, 1000)");
                Console.WriteLine("3. IPC: отдельный процесс-генератор + бинарный файл");
                Console.WriteLine("4. Выход");
                Console.Write("Выберите пункт: ");
                string? choice = Console.ReadLine();
                if (choice == "1") RunNormalBenchmark();
                else if (choice == "2") RunTriangleBenchmark();
                else if (choice == "3") RunIpcBenchmark();
                else if (choice == "4") return 0;
                else Console.WriteLine("Введите 1, 2, 3 или 4.");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("Ошибка: " + ex);
            return 1;
        }
    }

    private static void RunNormalBenchmark()
    {
        string path = Path.Combine(ResultsDir, "normal.csv");
        EnsureCsv(path, "size,threads,trial,time_ms,checksum");
        foreach (int n in Sizes)
        {
            Console.WriteLine($"\nГенерация матриц {n}x{n}...");
            int[,] a = MatrixOps.RandomMatrix(n, n, 0, 10, 1000 + n);
            int[,] b = MatrixOps.RandomMatrix(n, n, 0, 10, 2000 + n);
            long expected = MatrixOps.Checksum(MatrixOps.MultiplySequential(a, b));
            foreach (int threads in ThreadCounts)
            {
                var times = new List<double>();
                for (int trial = 1; trial <= Trials; trial++)
                {
                    var sw = Stopwatch.StartNew();
                    int[,] c = MatrixOps.MultiplyParallel(a, b, threads, ShowProgress);
                    sw.Stop();
                    long checksum = MatrixOps.Checksum(c);
                    if (checksum != expected) throw new InvalidOperationException($"Checksum mismatch: n={n}, threads={threads}");
                    times.Add(sw.Elapsed.TotalMilliseconds);
                    AppendCsv(path, $"{n},{threads},{trial},{sw.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture)},{checksum}");
                    Console.WriteLine($"n={n}, threads={threads}, trial={trial}: {sw.Elapsed.TotalSeconds:F2}s");
                }
                Console.WriteLine($"  Итог (без min/max): {TrimmedAverage(times):F2} ms");
            }
        }
        Console.WriteLine($"\nCSV сохранён: {path}");
    }

    private static void RunTriangleBenchmark()
    {
        string path = Path.Combine(ResultsDir, "triangle.csv");
        EnsureCsv(path, "size,threads,mode,trial,time_ms,checksum");
        int[] triangleSizes = { 500, 750, 1000 };
        foreach (int n in triangleSizes)
        {
            Console.WriteLine($"\nГенерация треугольной матрицы n={n}...");
            int[][] a = MatrixOps.RandomTriangle(n, 0, 10, 3000 + n);
            int[,] b = MatrixOps.RandomMatrix(n, n, 0, 10, 4000 + n);
            long expected = MatrixOps.Checksum(MatrixOps.MultiplyTriangleSequential(a, b));
            foreach (int threads in new[] { 1, 2, 4, 6, 12 })
            foreach (bool dynamic in new[] { false, true })
            {
                string mode = dynamic ? "dynamic" : "static";
                var times = new List<double>();
                for (int trial = 1; trial <= Trials; trial++)
                {
                    var sw = Stopwatch.StartNew();
                    int[,] c = MatrixOps.MultiplyTriangleParallel(a, b, threads, dynamic, ShowProgress);
                    sw.Stop();
                    long checksum = MatrixOps.Checksum(c);
                    if (checksum != expected) throw new InvalidOperationException("Triangle checksum mismatch.");
                    times.Add(sw.Elapsed.TotalMilliseconds);
                    AppendCsv(path, $"{n},{threads},{mode},{trial},{sw.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture)},{checksum}");
                    Console.WriteLine($"n={n}, threads={threads}, {mode}, trial={trial}: {sw.Elapsed.TotalSeconds:F2}s");
                }
                Console.WriteLine($"  Итог (без min/max): {TrimmedAverage(times):F2} ms");
            }
        }
        Console.WriteLine($"\nCSV сохранён: {path}");
    }

    private static void RunIpcBenchmark()
    {
        string path = Path.Combine(ResultsDir, "ipc.csv");
        EnsureCsv(path, "size,generator_total_ms,read_ms,file_bytes,checksum");
        foreach (int n in Sizes)
        {
            string bin = Path.Combine(ResultsDir, $"matrices_{n}.bin");
            var total = Stopwatch.StartNew();
            var psi = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine executable path."),
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("generator"); psi.ArgumentList.Add(n.ToString()); psi.ArgumentList.Add(bin);
            using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Generator failed to start.");
            proc.WaitForExit();
            if (proc.ExitCode != 0) throw new InvalidOperationException("Generator process failed.");
            total.Stop();
            var read = Stopwatch.StartNew();
            var (a, b) = MatrixOps.ReadMatrices(bin);
            read.Stop();
            long checksum = MatrixOps.Checksum(MatrixOps.MultiplySequential(a, b));
            long bytes = new FileInfo(bin).Length;
            AppendCsv(path, $"{n},{total.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture)},{read.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture)},{bytes},{checksum}");
            Console.WriteLine($"n={n}: запуск генератора+создание файла {total.Elapsed.TotalSeconds:F2}s; чтение {read.Elapsed.TotalMilliseconds:F2}ms; файл {bytes} bytes");
        }
        Console.WriteLine($"\nCSV сохранён: {path}");
    }

    private static void GeneratorMode(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("generator <size> <file>");
        int n = int.Parse(args[1]);
        string path = args[2];
        int[,] a = MatrixOps.RandomMatrix(n, n, 0, 10, 12345 + n);
        int[,] b = MatrixOps.RandomMatrix(n, n, 0, 10, 54321 + n);
        MatrixOps.WriteMatrices(path, a, b);
    }

    private static void ShowProgress(int done, int total)
    {
        int width = 30;
        int filled = total == 0 ? width : (int)(width * done / total);
        string bar = new string('#', filled) + new string('-', width - filled);
        Console.Write($"\r[{bar}] {done * 100 / Math.Max(total, 1),3}% ({done}/{total})");
        if (done >= total) Console.WriteLine();
    }

    private static double TrimmedAverage(List<double> values)
    {
        if (values.Count < 3) return values.Average();
        var sorted = values.OrderBy(x => x).ToList();
        return sorted.Skip(1).Take(sorted.Count - 2).Average();
    }

    private static void EnsureCsv(string path, string header)
    {
        if (!File.Exists(path)) File.WriteAllText(path, header + Environment.NewLine, Encoding.UTF8);
    }
    private static void AppendCsv(string path, string line) => File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
}

public static class MatrixOps
{
    public static int[,] RandomMatrix(int rows, int cols, int min, int maxExclusive, int seed)
    {
        var r = new Random(seed); var m = new int[rows, cols];
        for (int i = 0; i < rows; i++) for (int j = 0; j < cols; j++) m[i, j] = r.Next(min, maxExclusive);
        return m;
    }
    public static int[][] RandomTriangle(int n, int min, int maxExclusive, int seed)
    {
        var r = new Random(seed); var a = new int[n][];
        for (int i = 0; i < n; i++) { a[i] = new int[i + 1]; for (int j = 0; j <= i; j++) a[i][j] = r.Next(min, maxExclusive); }
        return a;
    }
    public static int[,] MultiplySequential(int[,] a, int[,] b)
    {
        Validate(a, b); int n = a.GetLength(0), m = a.GetLength(1), k = b.GetLength(1); var c = new int[n, k];
        for (int i = 0; i < n; i++) for (int t = 0; t < m; t++) { int av = a[i, t]; for (int j = 0; j < k; j++) c[i, j] += av * b[t, j]; }
        return c;
    }
    public static int[,] MultiplyParallel(int[,] a, int[,] b, int threads, Action<int,int>? progress = null)
    {
        Validate(a, b); if (threads < 1) throw new ArgumentOutOfRangeException(nameof(threads));
        int n = a.GetLength(0), m = a.GetLength(1), k = b.GetLength(1); var c = new int[n, k];
        int workers = Math.Min(threads, n); int done = 0;
        Thread[] ts = new Thread[workers];
        for (int w = 0; w < workers; w++)
        {
            int start = w * n / workers, end = (w + 1) * n / workers;
            ts[w] = new Thread(() => { for (int i = start; i < end; i++) { for (int t = 0; t < m; t++) { int av = a[i,t]; for (int j = 0; j < k; j++) c[i,j] += av * b[t,j]; } Interlocked.Increment(ref done); } });
            ts[w].Start();
        }
        WaitWithProgress(ts, () => Volatile.Read(ref done), n, progress); return c;
    }
    public static int[,] MultiplyTriangleSequential(int[][] a, int[,] b)
    {
        ValidateTriangle(a, b); int n = a.Length, k = b.GetLength(1); var c = new int[n,k];
        for (int i=0;i<n;i++) for (int t=0;t<=i;t++) { int av=a[i][t]; for(int j=0;j<k;j++) c[i,j]+=av*b[t,j]; }
        return c;
    }
    public static int[,] MultiplyTriangleParallel(int[][] a, int[,] b, int threads, bool dynamic, Action<int,int>? progress = null)
    {
        ValidateTriangle(a,b); if(threads<1) throw new ArgumentOutOfRangeException(nameof(threads)); int n=a.Length,k=b.GetLength(1); var c=new int[n,k]; int workers=Math.Min(threads,n); int done=0,next=0; object gate=new(); Thread[] ts=new Thread[workers];
        for(int w=0;w<workers;w++)
        {
            int start=w*n/workers,end=(w+1)*n/workers;
            ts[w]=new Thread(()=>{
                if(!dynamic){ for(int i=start;i<end;i++){Compute(i);Interlocked.Increment(ref done);} }
                else { while(true){ int row; lock(gate){if(next>=n)break;row=next++;} Compute(row);Interlocked.Increment(ref done); } }
            }); ts[w].Start();
        }
        WaitWithProgress(ts,()=>Volatile.Read(ref done),n,progress);return c;
        void Compute(int i){for(int t=0;t<=i;t++){int av=a[i][t];for(int j=0;j<k;j++)c[i,j]+=av*b[t,j];}}
    }
    public static long Checksum(int[,] c){long sum=0;for(int i=0;i<c.GetLength(0);i++)for(int j=0;j<c.GetLength(1);j++)sum+=c[i,j];return sum;}
    public static void WriteMatrices(string path,int[,] a,int[,] b)
    { using var s=new BinaryWriter(File.Create(path)); s.Write(a.GetLength(0));s.Write(a.GetLength(1));s.Write(b.GetLength(0));s.Write(b.GetLength(1)); for(int i=0;i<a.GetLength(0);i++)for(int j=0;j<a.GetLength(1);j++)s.Write(a[i,j]);for(int i=0;i<b.GetLength(0);i++)for(int j=0;j<b.GetLength(1);j++)s.Write(b[i,j]); }
    public static (int[,],int[,]) ReadMatrices(string path)
    { using var s=new BinaryReader(File.OpenRead(path));int ar=s.ReadInt32(),ac=s.ReadInt32(),br=s.ReadInt32(),bc=s.ReadInt32();if(ac!=br)throw new InvalidDataException("Invalid matrix dimensions in file.");var a=new int[ar,ac];var b=new int[br,bc];for(int i=0;i<ar;i++)for(int j=0;j<ac;j++)a[i,j]=s.ReadInt32();for(int i=0;i<br;i++)for(int j=0;j<bc;j++)b[i,j]=s.ReadInt32();return(a,b);}
    private static void WaitWithProgress(Thread[] threads,Func<int> getDone,int total,Action<int,int>? progress)
    { int last=-1;while(true){int done=getDone();if(progress!=null && done!=last){progress(done,total);last=done;}bool alive=false;foreach(var t in threads)if(t.IsAlive){alive=true;break;}if(!alive)break;Thread.Sleep(100);}foreach(var t in threads)t.Join();progress?.Invoke(total,total); }
    private static void Validate(int[,] a,int[,] b){if(a.GetLength(1)!=b.GetLength(0))throw new ArgumentException("A columns must equal B rows.");}
    private static void ValidateTriangle(int[][] a,int[,] b){if(a.Length!=b.GetLength(0))throw new ArgumentException("Triangle size must equal B rows.");for(int i=0;i<a.Length;i++)if(a[i].Length!=i+1)throw new ArgumentException("Triangle rows must have i+1 elements.");}
}
