using System.Net.Sockets;
using AzureClub.P0.Start;

namespace P0.Start.Tests;

public sealed class FailureMessageTests
{
    private static readonly StartArguments SharedServer = StartArguments.Parse(["--runtime", "serwer", "--port", "4500", "--token", "t"], null);

    [Fact]
    public void Rejected_token_points_to_token_printed_by_server()
    {
        var message = StartExample.DescribeFailure(new InvalidOperationException("AUTHENTICATION_FAILED"), SharedServer);

        message.ShouldNotBeNull();
        message.ShouldContain("token");
        message.ShouldContain(StartArguments.TokenVariable);
    }

    [Fact]
    public void Refused_connection_points_to_server_command()
    {
        var message = StartExample.DescribeFailure(new SocketException((int)SocketError.ConnectionRefused), SharedServer);

        message.ShouldNotBeNull();
        message.ShouldContain("127.0.0.1:4500");
        message.ShouldContain("serwer");
    }

    [Fact]
    public void Other_failures_are_not_rewritten()
    {
        StartExample.DescribeFailure(new InvalidOperationException("inny błąd"), SharedServer).ShouldBeNull();
    }
}
