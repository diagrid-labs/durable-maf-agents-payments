using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;

namespace InvoicePayments.AppHost;

// note: The Dapr sidecar is a separate resource, so the service's WaitFor(statestore) doesn't apply to it.
// Without this, daprd can start before Valkey accepts connections (for example while its image is
// being pulled), fail to load the state component and exit.
// see: https://gist.github.com/davidfowl/86a7c0fd3e419f5714d0c03c8c1bca3c
class FlowDaprSidecarAnnotations : IDistributedApplicationEventingSubscriber
{
    public Task SubscribeAsync(
        IDistributedApplicationEventing eventing,
        DistributedApplicationExecutionContext executionContext,
        CancellationToken cancellationToken)
    {
        eventing.Subscribe<BeforeStartEvent>((@event, _) =>
        {
            var resourceMap = @event.Model.Resources.ToDictionary(r => r.Name, r => r);

            resourceMap["invoice-payments-dapr-cli"].Annotations.Add(new WaitAnnotation(resourceMap["statestore"], WaitType.WaitUntilHealthy));

            return Task.CompletedTask;
        });

        return Task.CompletedTask;
    }
}
