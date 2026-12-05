using Enkidu.Cli;
using Enkidu.Service;

return args is ["serve"] ? await ServeCommand.RunAsync() : CliApp.Run(args);
