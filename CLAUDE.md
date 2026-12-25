# Nodi

Nodi is a .NET framework for systems modelled as a tree of typed nodes. The documents in `doc/` are its specification: `doc/nodi_core_reference.md` holds the core laws, and the other documents build on it. `doc/docs_roadmap.md` tracks what is still to be decided.

## Working on the specification

- Change the document first, then the kernel. Every law is checked by a test.
- A behaviour found while building that no document states is proposed as a change to the document before it counts as settled.
- When one document needs another to change (typically the core), the change is written into that other document.
- The rows of a Decisions table and the Open questions belong to the user. Ask about them; do not treat a proposal as settled.

## Writing and editing documents

All writing in `doc/` and in the top-level `README.md` follows [doc/nodi_style_guide.md](doc/nodi_style_guide.md). Read it before writing or editing a document.

An editorial pass works through a document in order, one unit at a time: a paragraph, a law, a list item, a table cell, a heading or a code comment. Do not skip units, and do not rewrite several at once.

For each unit:

1. Compare it with the guide, and draft an edit.
2. Check the draft against the original: who acts, what happens, its force (law, requirement, recommendation, option or description), its conditions, exceptions, scope, certainty and timing.
3. If the meaning is preserved and nothing else needs the user, write the edit into the file and go on to the next unit.

Stop and ask the user when:

- the meaning of the original is unclear, or the edit cannot preserve it exactly;
- a term is needed that the guide's terminology does not settle, or a term would be used in a new sense;
- the edit would change a heading, a law's wording beyond its English, or an example's code;
- a technical error or inconsistency is found that the edit cannot work around. Other findings are not fixed in the edit; collect them and report them at the next stop.

When stopping, show the original, the proposed edit, the significant changes, and either **Semantic preservation: Verified** or **Semantic preservation: Needs clarification**. Also list the units that were written into the file since the last stop, so that the user can review them in the diff.

Once the user has reviewed a unit, do not change it again without saying so. When a stop settles a question of style or terminology, propose the matching change to the style guide.

Do not commit unless the user asks.
