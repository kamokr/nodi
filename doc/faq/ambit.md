An **ambit** is the node type that splits the Strom tree into areas of administration. It's what we renamed `Strom.Site` to.

**What it is** ([strom_core_reference.md](doc/strom_core_reference.md), next to the table of core types):
> An **ambit** is the extent of an authority: a part of the tree with accounts and roles of its own, such as a region, a site, a customer or a department. Ambits may hold ambits.

**What it does:**
- **Holds accounts and roles.** `Strom.Role` and `Strom.Account` can be created only under the root or an ambit.
- **Bounds authority.** A role grants its permissions on its nodes and everything under them. An ambit's administrator is an account in that ambit with a role that grants `*` there, the same way the server's administrator does it at the root.
- **Passes roles down.** A role of an ambit can be given to the accounts of an ambit under it, and grants them the same, but only in that lower ambit. For example, a region's role can go to a site's accounts.
- **Holds what modules bring.** A module's nodes sit directly under ambits (a recorder under a site, for example). What a module keeps for an ambit is stored on the ambit itself, through extensions such as `Cctv.OfAmbits`.
- **Is deleted in one write.** Deleting an ambit takes everything in it along, its accounts included, and restoring it brings it all back. That's why `ManageAmbits` is "a permission for few".

**Example tree:**
```
root
└── Region North        Strom.Ambit
    ├── tom, technicians
    └── Site A          Strom.Ambit
        ├── olga, operators
        └── Recorder 1  Cctv.Recorder
```

Every ambit has only `Strom.Name` and `Strom.Tags`. Everything else on it comes from modules.