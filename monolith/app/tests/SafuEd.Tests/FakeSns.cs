using Amazon;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;

namespace SafuEd.Tests;

/// <summary>Stands in for AWS SNS. It remembers what it was asked, and never uses the network.</summary>
public class FakeSns() : AmazonSimpleNotificationServiceClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1)
{
    public List<PublishRequest> Published { get; } = [];
    /// <summary>Each live subscription's email address and filter policy, by ARN.</summary>
    public Dictionary<string, (string Email, string Filter)> Subscriptions { get; } = [];

    public Exception? PublishError { get; set; }
    /// <summary>Makes publishing hang forever, like an SNS that never answers.</summary>
    public bool NeverAnswers { get; set; }
    public Exception? SubscribeError { get; set; }
    public Exception? UnsubscribeError { get; set; }

    public void Reset()
    {
        Published.Clear();
        Subscriptions.Clear();
        NeverAnswers = false;
        PublishError = SubscribeError = UnsubscribeError = null;
    }

    public override Task<PublishResponse> PublishAsync(PublishRequest request, CancellationToken cancel = default)
    {
        if (PublishError is not null) throw PublishError;
        if (NeverAnswers) return new TaskCompletionSource<PublishResponse>().Task;
        Published.Add(request);
        return Task.FromResult(new PublishResponse());
    }

    public override Task<SubscribeResponse> SubscribeAsync(SubscribeRequest request, CancellationToken cancel = default)
    {
        if (SubscribeError is not null) throw SubscribeError;
        Assert.Equal("email", request.Protocol);
        Assert.Equal(TestApp.TopicArn, request.TopicArn);
        // Without this, SNS returns "pending confirmation" instead of an ARN we can save.
        Assert.True(request.ReturnSubscriptionArn);
        var arn = $"{request.TopicArn}:{Guid.NewGuid()}";
        Subscriptions[arn] = (request.Endpoint, request.Attributes?.GetValueOrDefault("FilterPolicy") ?? "{}");
        return Task.FromResult(new SubscribeResponse { SubscriptionArn = arn });
    }

    public override Task<SetSubscriptionAttributesResponse> SetSubscriptionAttributesAsync(
        SetSubscriptionAttributesRequest request, CancellationToken cancel = default)
    {
        if (!Subscriptions.TryGetValue(request.SubscriptionArn, out var subscription))
            throw new NotFoundException("Subscription does not exist");
        Assert.Equal("FilterPolicy", request.AttributeName);
        Subscriptions[request.SubscriptionArn] = (subscription.Email, request.AttributeValue);
        return Task.FromResult(new SetSubscriptionAttributesResponse());
    }

    public override Task<UnsubscribeResponse> UnsubscribeAsync(
        UnsubscribeRequest request, CancellationToken cancel = default)
    {
        if (UnsubscribeError is not null) throw UnsubscribeError;
        if (!Subscriptions.Remove(request.SubscriptionArn)) throw new NotFoundException("Subscription does not exist");
        return Task.FromResult(new UnsubscribeResponse());
    }
}
