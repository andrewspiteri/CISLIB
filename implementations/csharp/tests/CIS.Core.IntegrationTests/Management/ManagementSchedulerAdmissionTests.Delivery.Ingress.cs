using System.Net;
using System.Text.Json;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Security;
using CIS.Tests.IntegrationTests.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeRm04IngressRecoversTheOriginalEventAfterReceiptLossAndRejectsChangedOrUnauthorizedMeaning()
    {
        var selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        var clientBuilder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], DisableDefaults = true });
        clientBuilder.Logging.ClearProviders();
        fixture.RegisterBoundSchedulerClient(clientBuilder.Services, "workload-b", "rm04-native-source");
        using IHost clients = clientBuilder.Build();
        await clients.StartAsync();
        try
        {
            var port = new LoseOneEventReceipt(clients.Services.GetRequiredService<IManagementTriggerEventPort>());
            var codec = new ManagementSchedulerEventSubmissionCodec();
            var handler = new ManagementSchedulerEventMessageHandler(port, "managed-b", "Development",
                EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName);
            await using PostgresMessageFixture inbox = await PostgresMessageFixture.CreateAsync();
            await using RabbitMqMessageFixture broker = await RabbitMqMessageFixture.CreateAsync(withRequests: false,
                transformSnapshot: initial => new(new MessagingOptions(),
                    [new MessageRouteDefinition<ManagementSchedulerEventSubmission>("events", MessageKind.Event, codec)],
                    [new("Messaging", "Messaging")],
                    [new MessageSubscriptionDefinition<ManagementSchedulerEventSubmission>("A", "Messaging", "events", codec,
                        _ => handler, (_, value, _, _) => ValueTask.FromResult(new CapabilityTarget(EnvironmentOptions.ApplicationName,
                            EnvironmentOptions.EnvironmentName, SchedulerAuthority.TriggerResource,
                            SchedulerAuthority.Resource(value.ApplicationId, value.TriggerId))), [SchedulerAuthority.EventSubmit])]),
                configureSecurity: security => SchedulerDeliveryPolicy(security, "managed-b", "Development",
                    SchedulerAuthority.EventSubmit, SchedulerAuthority.TriggerResource,
                    SchedulerAuthority.Resource(fixture.ApplicationB, setup.TriggerId), independentDeliveryPrincipal: true));
            await using var resources = new MessagingResourceBudget(broker.Snapshot.Settings);
            await using var dispatcher = new MessageDispatcher(broker.Services, broker.Snapshot, inbox.Store, inbox.Factory,
                resources, broker.Local, new MessageDeliveryDispositionCoordinator(broker.Snapshot, inbox.Store, inbox.Factory, broker.Local));
            var capture = new SchedulerDispatchCapture(dispatcher);
            await broker.Transport.StartAsync(capture.ReceiveAsync);
            string eventId = Guid.NewGuid().ToString("D");
            var submission = new ManagementSchedulerEventSubmission(fixture.ApplicationB, setup.TriggerId,
                new(1, eventId, Timestamp(), EventContract, "{\"Value\":\"secured occurrence\"}"));
            EncodedMessage first = SchedulerIngressMessage(codec, submission);
            await broker.PublishRawAsync(first.CopyBytes(), "other");
            MessageDispatchResult lost = await capture.NextAsync();
            Assert.AreNotEqual(MessageDispatchOutcome.Handled, lost.Outcome,
                "A discarded actual Management receipt must not be described as a secured inbox success.");
            Assert.AreEqual(1, port.AcceptedBeforeLoss);
            Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
            Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
            Assert.AreEqual(0L, await Rows(fixture, "scheduler_attempt"));
            ManagementSchedulerRunCapsule original = (await Capsules(fixture)).Single();

            // A fresh permitted producer delivery retains the original occurrence identity.
            // It needs only the short event admission, never the later Job callback lifetime.
            EncodedMessage recovered = SchedulerIngressMessage(codec, submission);
            await broker.PublishRawAsync(recovered.CopyBytes(), "other");
            Assert.AreEqual(MessageDispatchOutcome.Handled, (await capture.NextAsync()).Outcome);
            await broker.PublishRawAsync(recovered.CopyBytes(), "other");
            Assert.AreEqual(MessageDispatchOutcome.Duplicate, (await capture.NextAsync()).Outcome);
            Assert.AreEqual(2, port.Submissions);
            CollectionAssert.AreEqual(ManagementSchedulerWire.EncodeResponse(original),
                ManagementSchedulerWire.EncodeResponse((await Capsules(fixture)).Single()));
            Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
            Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
            Assert.AreEqual(0L, await Rows(fixture, "scheduler_attempt"));

            var changed = submission with
            {
                Command = submission.Command with
                {
                    PayloadJson = "{\"Value\":\"changed occurrence\"}"
                }
            };
            await broker.PublishRawAsync(SchedulerIngressMessage(codec, changed).CopyBytes(), "other");
            Assert.AreNotEqual(MessageDispatchOutcome.Handled, (await capture.NextAsync()).Outcome);
            Assert.AreEqual((int)HttpStatusCode.Conflict, port.LastStatus);
            int beforeDenied = port.Submissions;
            await broker.PublishRawAsync(SchedulerIngressMessage(codec, submission).CopyBytes(), "service");
            Assert.AreNotEqual(MessageDispatchOutcome.Handled, (await capture.NextAsync()).Outcome);
            Assert.AreEqual(beforeDenied, port.Submissions, "A broker-authenticated but ungranted subject cannot reach the common event port.");
            CollectionAssert.AreEqual(ManagementSchedulerWire.EncodeResponse(original),
                ManagementSchedulerWire.EncodeResponse((await Capsules(fixture)).Single()));
            Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
            Assert.AreEqual(0L, await Rows(fixture, "scheduler_attempt"));
        }
        finally
        {
            await clients.StopAsync();
        }
    }

    private static EncodedMessage SchedulerIngressMessage(ManagementSchedulerEventSubmissionCodec codec,
        ManagementSchedulerEventSubmission submission)
        => MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Event, codec.Contract, "managed-b", "Development",
            DateTimeOffset.UtcNow, codec.Encode(submission)));

    private static void SchedulerDeliveryPolicy(SecurityOptions security, string application, string environment,
        string capability, string resourceType, string resource, bool independentDeliveryPrincipal = false)
    {
        SecurityProfile original = security.Profiles.Single();
        SecuritySubject trusted = original.IdentityMappings[independentDeliveryPrincipal ? 1 : 0].Subject;
        SecurityIdentityMapping[] mappings = original.IdentityMappings.Select(item =>
            item.Subject == trusted ? new SecurityIdentityMapping(item.Subject, application, environment) : item).ToArray();
        security.Profiles.Clear();
        security.Profiles.Add(new(original.Alias, original.Kind, original.Roles,
            authenticationScheme: original.AuthenticationScheme, identityMappings: mappings));
        security.Capabilities.Add(capability);
        security.Grants.Add(new(original.Alias, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
            subject: trusted, resourceSelection: CapabilityResourceSelection.ExactResource,
            resourceType: resourceType, resourceIdentifier: resource));
    }

    private sealed class LoseOneEventReceipt(IManagementTriggerEventPort actual) : IManagementTriggerEventPort
    {
        internal int Submissions;
        internal int AcceptedBeforeLoss;
        internal int LastStatus;

        public async Task<ManagementSchedulerCallResult<ManagementSchedulerEventReceipt>> SubmitEventAsync(string applicationId,
            string triggerId, ManagementSchedulerEventCommand command, ManagementCallOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Submissions);
            var result = await actual.SubmitEventAsync(applicationId, triggerId, command, options, cancellationToken);
            if (result.Exchange.Context.HttpStatusCode is not int observedStatus)
            {
                throw new AssertFailedException("The real native HTTP exchange must supply its observed status before the controlled receipt-loss boundary.");
            }
            LastStatus = observedStatus;
            if (result.Exchange.Success && Interlocked.CompareExchange(ref AcceptedBeforeLoss, 1, 0) == 0)
            {
                throw new IOException("Controlled loss after the actual native event admission response; the original EventId remains recoverable.");
            }
            return result;
        }

        public Task<ManagementSchedulerCallResult<ManagementSchedulerEventReceipt>> GetEventReceiptAsync(string applicationId,
            string triggerId, string eventId, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
            => actual.GetEventReceiptAsync(applicationId, triggerId, eventId, options, cancellationToken);
    }

    private sealed class SchedulerDispatchCapture(MessageDispatcher dispatcher, int maximumResults = 8)
    {
        private readonly System.Threading.Channels.Channel<MessageDispatchResult> results =
            System.Threading.Channels.Channel.CreateBounded<MessageDispatchResult>(maximumResults);

        internal async Task ReceiveAsync(IMessageDelivery delivery, CancellationToken token)
        {
            try
            {
                MessageDispatchResult result = await dispatcher.DispatchAsync(delivery, token);
                if (!results.Writer.TryWrite(result))
                {
                    throw new InvalidOperationException("The fixed fixture delivery set exceeded its declared result bound.");
                }
            }
            catch (Exception error)
            {
                results.Writer.TryComplete(error);
                delivery.RequestConsumerStop("fixture.scheduler_delivery_failed");
            }
        }

        internal async Task<MessageDispatchResult> NextAsync()
            => await results.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
    }
}
