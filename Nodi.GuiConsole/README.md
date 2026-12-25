# Nodi.GuiConsole

A generic console for any [Nodi](https://github.com/kamokr/nodi) server, as WinUI 3 views that an application embeds. It needs no declarations of the server's modules: it takes them from the server's description, so it shows the nodes of every module, including modules that are written after it.

- `ConsoleSession` signs an account in, and keeps its connection and its copy of the account's view.
- `SignInView` asks for the server's host name or IP address and its port, a login and a password, and connects to `https://host:port/`. With `Icon`, it shows the icon of the application above its title.
- `ConsoleView` shows the tree of nodes that the account sees, and lets the user edit their properties, invoke their actions, and create and delete nodes, as far as the account may. The user can save the files that properties hold, and choose files for properties and for the arguments of actions, which the view uploads. With `Filter`, the application can have the tree show the ambits with only the roles, only the accounts, or only the other nodes, for example to give each of them a page of its own. It shows what a role grants as a tree of check boxes, in which each permission is above those that it implies. When the user edits or creates a role, the nodes on which the role grants its permissions are a tree of check boxes too. At its top is the node that the role is under, because a role does not reach beyond that node. The tree does not contain roles, accounts or the nodes under them, because a role cannot list them. With `MayInvoke` and `Invoke`, the application can offer an action in its own menus, such as changing the account's password.

It targets .NET 10 and the Windows App SDK 1.8, and is released on its own, with a version of its own.
