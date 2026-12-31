# ADR 0098: Role tables instead of Casbin.NET

Status: accepted (2026-12-31). Supersedes decisions 1, 2 and 4 of ADR 0074 (the package, its model and its enforcer).

## Context

ADR 0074 brought in Casbin.NET because roles were expected to need inheritance and rules per domain. What shipped needs
neither: a user has one role in a team, a role is a flat list of permissions, and the stores already look the role up for
the right team or collection. Each check built an enforcer from two model texts only to ask whether one string is in a
fixed list.

## Options

1. **Keep Casbin.NET.** Ready for inheritance or conditions, at the cost of a package, two models, two enforcer builders
   and a new enforcer per team check.
2. **Role tables in code.** Two dictionaries from role to `object:action` permissions, plus the custom roles the store holds.

## Decision

Option 2. `TeamRbac` in `Ghostman.Server` holds one table for team roles and one for collection roles, and a check is a
lookup. `Casbin.NET` is no longer an approved package.

Unchanged from ADR 0074: custom roles stay in the store (decision 3), clients get resolved permissions (decision 5), and
the invariants hold:

- **Owner floor:** built-in roles come first, so a custom role can never change what `owner` may do.
- **Store parity:** both stores ask the same `TeamRbac` methods.
- **Fail closed:** an unknown, blank or invited role gets no permissions, and a stored permission that is not assignable
  to a custom role is ignored.

## Consequences

- One package less in the server, and no enforcer is built per request.
- Role inheritance or conditions on a permission would need new code, or a new ADR to bring an engine back.
