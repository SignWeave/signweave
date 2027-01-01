# SignWeave.Attributes

Optional attributes for the source of an ASP.NET Core backend whose clients [SignWeave](https://github.com/SignWeave/signweave) generates. A backend that needs none of them does not need this package.

| Attribute | Effect |
|---|---|
| `[ClientInclude]`, `[ClientExclude]` | takes a type, a controller or a hub into the clients, or leaves it out. `[ClientExclude]` also leaves out a single action, hub method or event. Neither has an effect on a property (warning `SW4005`): `[JsonIgnore]` keeps one off the wire |
| `[ClientRename("Name")]` | gives a type, a controller, a hub, an action, a hub method or an event another name in the clients; what is on the wire stays the same. A property gets another name in the .NET client only: in TypeScript, Vue and React it keeps its wire name (warning `SW4004`) |
| `[ClientQuery]`, `[ClientMutation]` | says whether an action only reads or changes something, where its HTTP method does not tell |
| `[HubReceiver(typeof(IReceiver))]` | names the interface with the events of a SignalR hub that is no `Hub<TClient>` |
| `[HubSendEvent("name", typeof(Payload))]` | declares an event that a hub sends by its name with `SendAsync` |

They are only read in the source and change nothing at run time.

- [Filters and renames](https://signweave.dev/docs/reference/configuration/)
- [Hub clients](https://signweave.dev/docs/reference/hub-clients/)
- [Changelog](https://github.com/SignWeave/signweave/blob/main/CHANGELOG.md)
