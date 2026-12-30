# Why Agni

[Back to the README](../README.md)

Most bugs are not typos. They are broken assumptions: a discount that can make a price
negative, a count that can be zero, a sum that can overflow. Tests catch the cases someone
thought of. Agni tries to cover all of them.

## The problem

Software is now written faster than people can check it. AI assistants produce whole
functions in seconds, and the slow, error-prone step has become the review: does this code
really do what it should, for every input, including the ones nobody thought to test?

Tests answer that question for a handful of examples. Code review answers it for whatever the
reviewer happened to notice. Tools that can give a real guarantee, formal verification, have
existed for decades, but they ask for specialist knowledge and rarely fit into ordinary
projects. So most code ships on trust.

## What Agni sets out to achieve

**Make proven-correct code the normal way to write everyday .NET software.** Concretely:

- **Every claim about the code is checked by a machine.** A function states what it needs
  and what it guarantees. Agni proves it for every allowed input, shows an input that breaks
  it, or says `not sure`.
- **People review intent, not implementation.** A reviewer reads a few lines of promises in
  plain words (`agni contracts`) instead of every line of the body. If the promises are right
  and proved, the body is right.
- **AI can write code that you can trust.** An AI agent's output is held to the same proofs,
  so a confident but wrong answer is caught before it lands, with the failing input to fix it.
- **Proofs you do not have to take on faith.** Every proof is re-checked by a small,
  separate proof kernel, and a second, independently written checker keeps that kernel honest
  in Agni's own test suite.
- **No new world to move to.** Agni compiles to ordinary .NET, uses NuGet packages and .NET
  libraries, builds with `dotnet build` and is callable from C#. You can start with one
  library inside an existing system.

## How it helps

| You are | Agni gives you |
|---|---|
| **A developer** | Bugs found while you write the code, each with the exact input that triggers it, and no overflow or divide-by-zero left to chance. |
| **A reviewer or lead** | A short list of promises to approve instead of a long diff to read, and an approval lock that flags any later change to an approved promise. |
| **A team using AI assistants** | Code from a model that has been checked and repaired against its promises before anyone reads it. Mistakes go back to the model, not to your reviewers. |
| **A business** | Fewer production incidents from edge cases, promises that serve as always-current documentation, and an audit trail of what was proved, what was only tested and who approved it. |

## What it looks like in practice

- A pricing function promises never to return a negative amount. A one-character slip breaks
  that for a 20% discount. Agni reports it with the exact input, before any customer sees it.
- A team lets an AI assistant add features. A change is written only when the code checks
  cleanly, nothing new is broken and no approved promise was changed behind the team's back.
- A library publishes its promises inside its package. Every program that uses it is checked
  against those promises, without needing the library's source.
