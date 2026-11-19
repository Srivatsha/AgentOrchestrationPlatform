// File: Program.cs
// Entry point of the PDF worker process. It does nothing but connect the three raw standard streams to PdfWorkerHost: the PDF arrives on standard input, ONE
// JSON reply leaves on standard output, and the exit code says whether a reply was written. It deliberately uses the raw streams (Console.OpenStandardInput and
// Console.OpenStandardOutput), never a console writer, so nothing but the reply can reach standard output; it has no logging and reads no configuration.

using AgentPlatform.AgentRunner.Pdf.PdfPig;

using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
return PdfWorkerHost.Run(args, input, output);
