// File: Program.cs
// TEST-ONLY stand-in for the PDF worker process. The mode is the LAST command-line argument:
//   ok-empty    claims success with page count 1 and NO pages (a bogus OK; the Runner must reject it);
//   oversize    writes a reply larger than the protocol allows (30 MiB of valid-looking JSON padding);
//   malformed   writes text that is not JSON;
//   trailing    writes a valid failure reply followed by extra text;
//   unknown     writes a valid reply with an unknown field;
//   env         reports its environment variable NAMES (joined) in the metadata title of an otherwise valid one-page reply, and its working directory file count
//               in the author field, so a test can see exactly what the Runner handed over;
//   alloc       allocates native memory until the operating system refuses (a job memory limit), then exits 9; if it is never refused it claims success (so a
//               test fails when no limit exists);
//   sleep       reads its input, then sleeps for a long time (a hung worker);
//   exit7       reads its input and exits with code 7 and no reply.

using System.Runtime.InteropServices;
using System.Text;

var mode = args.Length > 0 ? args[^1] : string.Empty;
using var stdin = Console.OpenStandardInput();
using var stdout = Console.OpenStandardOutput();
var sink = new byte[64 * 1024];
while (stdin.Read(sink, 0, sink.Length) > 0)
{
}

static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

const string OnePage = "\"v\":1,\"errorCode\":null,\"pageCount\":1,\"truncated\":false,";
switch (mode)
{
    case "ok-empty":
        stdout.Write(Utf8("{" + OnePage + "\"metadata\":{\"title\":null,\"author\":null,\"created\":null,\"producer\":null},\"pages\":[]}"));
        return 0;
    case "oversize":
        {
            stdout.Write(Utf8("{\"v\":1,\"errorCode\":null,\"pageCount\":1,\"truncated\":false,\"pad\":\""));
            var pad = new byte[1024 * 1024];
            Array.Fill(pad, (byte)'a');
            for (var i = 0; i < 30; i++)
            {
                stdout.Write(pad);
            }

            stdout.Write(Utf8("\"}"));
            return 0;
        }
    case "malformed":
        stdout.Write(Utf8("this is not json"));
        return 0;
    case "trailing":
        stdout.Write(Utf8("{\"v\":1,\"errorCode\":\"INVALID_PDF\",\"pageCount\":0,\"truncated\":false,\"metadata\":{\"title\":null,\"author\":null,\"created\":null,\"producer\":null},\"pages\":[]} trailing"));
        return 0;
    case "unknown":
        stdout.Write(Utf8("{\"v\":1,\"errorCode\":\"INVALID_PDF\",\"pageCount\":0,\"truncated\":false,\"extra\":1,\"metadata\":{\"title\":null,\"author\":null,\"created\":null,\"producer\":null},\"pages\":[]}"));
        return 0;
    case "env":
        {
            var names = string.Join(",", Environment.GetEnvironmentVariables().Keys.Cast<string>().OrderBy(n => n, StringComparer.Ordinal));
            var files = Directory.GetFileSystemEntries(Directory.GetCurrentDirectory()).Length;
            stdout.Write(Utf8("{" + OnePage + "\"metadata\":{\"title\":\"" + names.Replace("\\", "\\\\", StringComparison.Ordinal) + "\",\"author\":\"" + files + "\",\"created\":null,\"producer\":null},"
                + "\"pages\":[{\"page\":1,\"text\":\"x\",\"charCount\":1,\"textCut\":false,\"tables\":[]}]}"));
            return 0;
        }
    case "alloc":
        {
            long total = 0;
            try
            {
                while (total < 3L * 1024 * 1024 * 1024)
                {
                    var block = Marshal.AllocHGlobal(16 * 1024 * 1024);
                    for (var offset = 0; offset < 16 * 1024 * 1024; offset += 4096)
                    {
                        Marshal.WriteByte(block, offset, 1);
                    }

                    total += 16 * 1024 * 1024;
                }
            }
            catch (OutOfMemoryException)
            {
                return 9;
            }

            stdout.Write(Utf8("{" + OnePage + "\"metadata\":{\"title\":null,\"author\":null,\"created\":null,\"producer\":null},\"pages\":[{\"page\":1,\"text\":\"x\",\"charCount\":1,\"textCut\":false,\"tables\":[]}]}"));
            return 0;
        }
    case "sleep":
        Thread.Sleep(TimeSpan.FromMinutes(5));
        return 0;
    case "exit7":
        return 7;
    default:
        return 8;
}
