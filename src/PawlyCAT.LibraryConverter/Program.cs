using System.Text;
using PawlyCAT.LibraryConverter;

Console.OutputEncoding = Encoding.UTF8;
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    cancellation.Cancel();
};
return await ConverterCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token);
