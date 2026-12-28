using System.ComponentModel;
using OpenVerse.Command;

try { return await new Commands(new Machine()).Run(args); }
catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
