# CIS.Messaging.RabbitMQ

Optional RabbitMQ AMQP 0-9-1 transport for `CIS.Messaging`. Applications select
and provision their broker, trusted native identity profile and bounded topology
explicitly. Core consumers do not acquire RabbitMQ.Client or a database provider.

A publisher with one finite event route and no local subscriptions can set
`RabbitMqOptions.ExternalReceiver` to observe an independently provisioned
receiver's queue. For example, `new RabbitMqExternalReceiver("payments-posted",
"balances", "Production", "posting", 1)` selects the exact recipient namespace,
subscription and prefetch. Configure the matching queue limit and provision
the binding before startup. A missing depth observation defers finite work.
Run the receiver's publisher for targeted retries. A publisher-only process
and receiver under one application and environment must use separate outboxes.

See the [provider guide](https://github.com/andrewspiteri/CISLIB/blob/main/docs/modules/messaging/rabbitmq.md)
and [module requirements](https://github.com/andrewspiteri/CISLIB/blob/main/planning/messaging/README.md).
A development package is not a published release or deployment qualification.
