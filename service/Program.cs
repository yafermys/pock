using System.Text;
using Microsoft.Extensions.Hosting.WindowsServices;
using PhoneControl;

Console.OutputEncoding = Encoding.UTF8;

// SCM tarafindan baslatildiysa veya "serve" verildiyse HTTP sunucusu calisir.
if (WindowsServiceHelpers.IsWindowsService() || (args.Length > 0 && args[0] == "serve"))
{
    return await ServiceHost.RunAsync(args);
}

return await Cli.RunAsync(args);
