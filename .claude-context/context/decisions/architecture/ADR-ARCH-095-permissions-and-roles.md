# ADR-ARCH-095 — What a person may do: permissions named by the code, roles stored as data, asked of Access at each request

Status: accepted
Date: 2026-12-29
Refs: issue #608; its design record (ADR-ORG-017):
https://github.com/michaelatsey/saas-btp/issues/608#issuecomment-8199415148 (choices D1 to D5, checks V1 to
V17) and https://github.com/michaelatsey/saas-btp/issues/608#issuecomment-8199415626 (rejected options, evidence,
assumptions); the maintainer's answers, in the body of #608; #609; `docs/domain/access.md`; ADR-ARCH-018;
ADR-ARCH-031 to ADR-ARCH-034; ADR-ARCH-040; ADR-ARCH-054; ADR-ARCH-082; ADR-ARCH-083.
Extends: ADR-ARCH-032 decisions 2 and 5; ADR-ARCH-033 decisions 1, 2 and 5; ADR-ARCH-034 decision 4;
ADR-ARCH-040 decision 5. Answers ADR-ARCH-031 decision 6. Section 10 says how, clause by clause.

## Context
The product can say who takes part in a workspace, not what they may do there. ADR-ARCH-031 decision 6 waits for a
process that produces a role: creating a site (#167) is the first that needs one, then inviting (#164), managing
access (#166) and the constats (#364).

The maintainer wants granular permissions, held through roles, that a company can later change without a change of
code. No function (« chef de chantier », « conducteur de travaux ») is written in the code as able or unable to do
something. A withdrawal holds at once.

Claude and Codex signed how a permission is asked (section 5) and the process and the order (section 9). The
maintainer settled the rest, and changed the order: BP-010 comes before the pilot. Nothing here is built.

## Decision

### 1. A permission, a role, a scope
- **Permission**: one act, named by a token. The module that performs the act owns its meaning. Access owns the
  list: a closed set in its domain, repeated by a `CHECK` (`sql.md`, Closed sets). A token enters the list with
  the process that needs it.
- **Level**: each token is asked either of a workspace or of the company, never of both. The row that gives a
  permission to a role carries its level, and the `CHECK` admits only the listed pairs.
- **Role**: a named set of permissions, stored as rows (`access.roles`, `access.role_permissions`). Nothing denies:
  what no role allows is refused.
- **Scope**: where a role is held. First the company: the role then counts in each of its workspaces where the person
  also has a current access. One workspace comes with BP-007, one site when a process needs it. A role held on a
  workspace or a site never answers a question asked of the company.
- **Function**: a word shown beside a name. It gives no right, and no code reads it to decide one.

### 2. The roles offered at the start

| Act | Token, level | Owner | Administrator | Authorized works manager | Collaborator |
|---|---|---|---|---|---|
| Create a site | `create_site`, workspace | yes | yes | yes | no |
| Invite a person | `invite_person`, company | yes | yes | no | no |
| Withdraw a person | `withdraw_person`, company | yes | yes | no | no |
| Give, change or withdraw a role | `give_role`, company | yes | yes | no | no |
| The same, for an administering role (section 4) | none: asked of the current owner | yes | no | no | no |
| Transfer the ownership (BP-008) | none: asked of the current owner | yes | no | no | no |
| Delete the company, the day it exists | none: asked of the current owner | yes | no | no | no |

Named, not settled here:
- **Giving a site to a person who already belongs to the company** is a permission apart from `invite_person`. #609
  names the relation, and its process fixes the token and the roles that hold it.
- **Recording, assigning, correcting, verifying and closing**: #364 fixes their tokens and their roles, and whether a
  person may verify their own work.

An administrator does all of the owner's daily work. A process that keeps an act to the owner says so, with the
maintainer's agreement.

### 3. Who changes the roles
- From the first invitation, a company chooses who holds which offered role.
- Only the product changes what an offered role allows, by a data script. The script keeps the rules of section 4:
  Owner keeps the four permissions of section 2 and every permission that another offered role allows, or nobody could give
  that role; Administrator stays an administering role whatever it allows.
- After the pilot, a company makes its own roles by copying one. `roles.organization_id`, null for an offered role, keeps
  the place. Such a role is assigned and edited by its company alone; an offered role is edited by no company; and nobody
  adds to a role, held by someone or not, a permission that they could not give directly.

### 4. The founder, the administrators, and the limit on giving
- **The owner.** The current owner holds the Owner role through the ownership itself. It is never assigned, given or
  withdrawn. The founding writes nothing new and no backfill is needed: a founder of an earlier company holds it as soon as
  the first script has run. An ownership that no organization references gives nothing (ADR-ARCH-033 decision 6).
- **Through the catalogue.** What Owner allows is read from its rows like any other role: a permission absent from them is
  refused to the owner too.
- **Never without an administrator.** An organization has exactly one current owner at all times (INV-ACCESS-02), so
  someone can always administer it. No count of the administrators is needed.
- **The others.** A person holds at most one role in a company. It ends with the membership, and joining again restores
  nothing.
- **Nobody gives more than they hold.** Giving, changing or withdrawing a role takes `give_role` and every permission of
  the former and of the new role, at the scope concerned. Withdrawing a person takes `withdraw_person` and every permission of
  their role. An invitation takes `invite_person` and every permission of the role it names. To *hold* a permission here is
  to have a role, at that scope, whose rows contain it, whatever its level: the rows of the two roles are compared. It is not
  the question of section 5, which would refuse `create_site` asked of the company, and it needs no access to a workspace.
- **An administering role is the owner's to give.** It is the Administrator role, by its identity, or any role that allows
  `give_role`. Only the current owner gives it, by an invitation included; changes a role into or out of it; withdraws it; or
  withdraws from the company a person who holds it. The second half of the definition closes a copy of Administrator made later
  under another name.
- **Nobody reaches the owner by managing members.** A role naming the current owner is refused, and so is ending their
  membership or their access by another person. The person who asks may not be able to see who the owner is: a check that
  cannot tell refuses.
- **At a transfer**, BP-008 ends any role either person held before, so that none comes back by itself, and says what
  role the former owner then receives.

Left to the processes: #164 says whether an invitation still gives its role once the person who sent it may no longer
give it. The maintainer's answers do not cover two cases, which #166 asks: whether an administrator may end only the *workspace
access* of another administrator, and whether a person, an administrator included, may leave the company by themselves.

### 5. How a permission is asked

**In the database.** Access publishes two functions, `security invoker`, `stable`. They are false without a subject, for
an unknown token and for a token asked at the wrong level, whatever the role.
- `access.may_in_workspace(permission, workspace_id)`: `access.may_act_in`, and a role that allows it, Owner included.
- `access.may_in_organization(permission, organization_id)`: a role held on the company that allows it, Owner included.

**In a module.** A module calls only functions of its own schema:

| Function | Answers | Is |
|---|---|---|
| `<module>.may_in_workspace(permission, workspace_id)` | May the person do this act in this workspace | `access.may_in_workspace` |
| `<module>.may_read_site(workspace_id, site_id)` | Does the person read this site | `access.may_act_in` of the workspace, until #609 |
| `<module>.may_on_site(permission, workspace_id, site_id)` | May the person do this act on this site | `may_read_site` and `may_in_workspace`, both |

`may_read_site` is the one predicate of a site's visibility. Every select policy on a site or on its data calls it, the
API reads through those policies and never asks it apart, and `may_on_site` goes through it: nobody acts on a site they do not
read. #609 changes its body, in each module, and nothing else in the module.

**Policies.** An insert requires the permission of its act. An update requires one of the permissions that change that
table, since a policy cannot tell two acts apart; the handler requires the exact one. No update moves a record to another
workspace or another site.

**The exact permission holds until the write.** Where a policy admits several permissions, one could be withdrawn between the
handler's question and its write while another still satisfies the policy. So the handler first takes a shared advisory
lock on the person's rights, for its transaction, then asks, then writes. Every transaction that changes the role or an
access of a person takes the same lock exclusively before it writes. The withdrawal then waits for the write under
way, or the handler waits for the withdrawal and sees it. It is the mechanism of ADR-ARCH-054 decision 4, with a key of its own.

**API.** The handler asks the same function, in its unit of work, before it writes. The policy still
decides, in the write itself.
- The target is hidden from the person, or does not exist: 404, the same answer.
- The target is visible and the permission is missing: 403, problem details whose `type` says `permission-required`.
- The founding keeps its own 403 (ADR-ARCH-040 decision 5), which is about the identity level.

**Screens.** Each workspace of `GET /api/v1/workspaces` gains `permissions`, an optional list of the workspace tokens
the person holds there. With #164, the organization's representation gains the company's. A screen tests a token, never a
role or a function. A list that is absent or could not be read, and a token it does not know, offer nothing. Rights on one
site, when they exist, are given apart and never enable the act in the whole workspace.

No permission is carried by an access token: a withdrawal would wait for the token to end.

### 6. `access.may_act_in`, and reading
- `access.may_act_in` is unchanged. It says who takes part in a workspace, not what they may do there.
- **Reading follows the site.** Belonging to a company does not give the data of all its sites. The owner and the
  administrators read every site of the company; the others read the sites given to them (INV-ACCESS-18).
- #609 decides how, in the policies, on the web and in what a device receives. `access.may_act_in` alone decides reading
  only until then. That is right only while the founder is alone: what #609 decides is built before #165 admits
  a second person.
- INV-ACCESS-05 holds: neither a role nor an ownership opens a workspace. Whether the owner and the administrators read the
  sites of a workspace where they have no access cannot arise while a company has one workspace. #609 settles it, before
  BP-007 adds a second.

### 7. The trace, and how a role is stored
- Giving, changing or withdrawing a role adds one row and changes none: person, company, rank, role or none, author, time.
  The highest rank counts. The rank is unique per person and company, so two changes at once meet there, and the
  second starts again from what is now true.
- Two tables hold the same rows. `access.role_assignments` is what the check reads, and a person sees only their own rows
  there. `access.role_register` is what those who hold `give_role` or `withdraw_person` read, for their company alone. Deferred
  keys, each way and on every shared column, keep the two equal.
- **Each insert policy, on both tables, makes every check of section 4 itself**: a deferred key never stands in for one
  (ADR-ARCH-033 decision 5), so no row gives a right before the commit that would refuse it.
- **An assignment never exists without its counterpart, even before the commit.** The register's row is written first and gives no
  right, since the check never reads it. The insert policy of `access.role_assignments` admits only a row equal to one already in
  the register, on every shared column, a row with no role included. A person who joins has no right to read the register:
  they see there the row that names them only as long as no assignment answers it, so nothing once it is committed.
  The deferred keys then refuse a register's row left alone.
- **No policy of a table that the check reads calls the check.** Otherwise it would call itself. A test on the catalogue
  holds this, not the order in which PostgreSQL evaluates a condition.
- Leaving the company adds a row with no role, then ends every current workspace access of the person in that company and
  the membership, in one transaction: `access.may_act_in` reads the access alone, so one left current would keep the
  workspace open. The policy that ends a membership requires that row to be the highest, and to have been added for that
  membership: one left by an earlier departure does not count. The other way round, a row added for a departure cannot be
  committed while that membership is current; any other row with no role takes `give_role`. So `withdraw_person` never
  takes a role away from someone who stays.
- Joining gives the role of the invitation addressed to that person, and no other; the person needs no `give_role` for it. If
  the role allows more than when the invitation was sent, it is not given until someone who may do so confirms it.
- The trace of the Owner role is the ownerships' own.

### 8. The limit of a subscription
A limit, such as a number of sites, is checked by the module that owns what is counted, in its handler, after the permission and
before the write, with a refusal `type` of its own. It is never a permission and never appears in `permissions`: the
person may do the act, their company's subscription is what stops it. Nothing of it is designed or built.

### 9. The process, and the order
**BP-010, « Give, change and withdraw a role »**, in Access. BP-003 names a role in the invitation, BP-004 gives it on
joining, BP-005 withdraws it with the membership, BP-008 moves the Owner role. BP-010 has no issue yet: the pull request of
#608 asks the maintainer to open it.

1. This decision and `docs/domain/access.md`.
2. #167: the two tables of roles, `access.may_in_workspace`, `permissions` in the list of workspaces, creating a site. Only the
   founder is there, and holds `create_site` through the ownership: no assignment, no backfill, no invitation.
   The founder creates the first real site on staging: it is part of #167's proof.
3. #609, before anyone else can enter a company and before a finding exists.
4. #164 and #165: the two tables of section 7, `access.may_in_organization`, a role in each invitation.
5. #166: the simple withdrawal.
6. #364: the permissions of the safety work, then the rights kept on the device.
7. BP-010 with its screen, then the pilot. Withdrawing a person and inviting them again is not how a role is corrected,
   though it stays possible and gives only the newly authorized role.
8. After the pilot: companies' own roles.

### 10. What this extends

| Clause | What it said | What is added |
|---|---|---|
| ADR-ARCH-031 decision 6 | No role or permission before a process produces one | #167 is that process |
| ADR-ARCH-032 decision 2 | A later permission is published by Access as its own function | The two functions of section 5; `access.may_act_in` stays the one workspace check |
| ADR-ARCH-032 decision 5 | The API never re-evaluates "may act in this workspace"; a hidden row is "not found", never "forbidden" | Both stand. The handler asks for a *permission*, through the function the policy calls, to choose the act and give the reason. 403 is for a target the person sees |
| ADR-ARCH-033 decisions 1 and 2 | A module's only dependency in the database, and its scripts' only one, is its `may_act_in` | The three functions of section 5, on the same terms: `security invoker`, granted to `saasbtp_api` only, the only things replaced when the module moves out |
| ADR-ARCH-033 decision 5 | Memberships and accesses are inserted by the current owner, for themselves | Stands for a founding. BP-003 to BP-005 and BP-010 add policies of their own, under sections 4 and 7 (ADR-ARCH-032 decision 4) |
| ADR-ARCH-034 decision 4 | One synchronous exception between modules, `may_act_in` | The same three functions, for the reasons below |
| ADR-ARCH-040 decision 5 | One 403, for a contact not confirmed | A second one, told apart by its `type` |

**Why neither an event nor a local copy**, for each of the three: a right withdrawn would last until its event is consumed, while
a withdrawal must hold at once. **Transactions**: the question is a read in the module's own transaction; no
transaction writes in two modules. **Availability**: while the modules share one database it adds no failure of its
own; if Access's tables cannot be read, the act is refused. **Extraction**: a module that moves out replaces its
functions, and the decision that moves it chooses between a late withdrawal and a synchronous call to Access, as
ADR-ARCH-033 already says of `may_act_in`.

### 11. Verification
This decision delivers documents. Each check of the design is proved by the tests its criterion asks for, on the diff that builds
the part. That issue names it on a line `Implements design: ...` (ADR-ORG-017).

| Check | Rule | Proved with |
|---|---|---|
| V1 Level of each token | Sections 1, 2, 5 | #167 for `create_site`; #164 for the three others, and for `create_site` refused when asked of the company; BP-007 for a narrower scope |
| V2 A company's own roles | Section 3 | Companies' own roles, after the pilot |
| V3 The two tables agree, no provisional right | Section 7 | #164: a counterpart missing, different, or with no role; an assignment read before the commit |
| V4 Changes, departures and returns in order, no access left after a departure | Sections 4, 7 | #164, #165, #166 |
| V5 The limit on giving, invitations included | Sections 4, 7 | #164, #165, BP-010 |
| V6 Owner derived alone; the trace | Sections 4, 7 | #167 for Owner; #164 for the trace; BP-008 for a transfer |
| V7 Who reads the register, without recursion | Section 7 | #164, #166 |
| V8 Owner through the catalogue | Sections 3, 4, 5 | #167 for `create_site` and unknown tokens; #164 for the company's tokens, one absent from Owner's rows refused to the current owner, and those asked at the wrong level |
| V9 The exact act | Section 5 | The first process with two acts on one table, #364 at the latest: the exact permission withdrawn between the question and the write, while another one on the table is kept |
| V10 404 and 403 | Section 5, API | #167 |
| V11 The applications and `permissions` | Section 5, Screens | #167 for the workspace's list, on the web; #164 for the company's, compared with `access.may_in_organization`; #364 on the field application |
| V12 The new dependencies | Section 10 | #167: functions, grants, no recursion; the first module with volume: the cost |
| V13, V14, V15 Offline work and rights | Not here | Go with #609, as the maintainer's answer to D4 says |
| V16 Withdrawn then invited again | Sections 4, 7, 9 | #166; ending an access alone leaves the role |
| V17 The first site alone | Sections 4, 9 | #167: founders from before and during the migration; neither « espace » nor « espace de travail » shown for one workspace |

## Consequences
- #167 can be designed: whoever holds `create_site` in the workspace creates a site, and today that is the founder.
- A new act costs a token, its rows in the offered roles and its check. A change of who may do it costs rows only.
- An authorized works manager can create a site, but reads only the sites given to them: #609 says how the creator gets theirs.
- `sql.md` (RLS) and `architecture.md` section 2 still tell a module to call its `may_act_in` alone. Where they differ, this
  decision applies: a site's policies call `may_read_site` and the permission functions. #167, the first to write
  such policies, brings both files up to date.
- ADR-ARCH-083 section 1 still sends a device every row of the workspaces its person may act in. #609 amends it.
- Scripts that write the offered roles run as `saasbtp_migrator`: they need a policy for that role, limited to rows with no
  `organization_id`, and check how many rows they wrote (`sql.md`, RLS).
- During a deployment the previous version of the API may meet a token it does not know: it passes it through as text.
- To try on the pinned PostgreSQL image, as `saasbtp_api`, two changes at once included, before #164 is designed in detail: the
  ranked rows, the two deferred keys, the register's row written first and read by the person who joins, a departure tied both ways to the end of its membership, and how an administrator's request can tell who the
  owner is, since `ownerships__select` shows a person their own ownerships only. If the two tables fail, a table of endings
  replaces them: a new decision.
- The cost of a check on a table with volume is not measured.

## Alternatives considered
- **Roles fixed in the code, only the assignments stored.** Changing what a role allows would need a release.
- **Copying the offered roles into each company.** Every new permission would need a backfill in every company.
- **Several roles at once for one person in a company.** Withdrawing one could leave the same right through another.
- **The Owner role stored as an assignment.** It repeats the ownership, must be kept equal to it, and needs a backfill.
- **Counting the administrators before a withdrawal.** Two withdrawals at once can both pass, and a policy counts only the
  rows its subject sees.
- **Administrators equal among themselves** (the design's proposal). The maintainer keeps the Administrator role to the owner.
- **Protecting the Administrator role by its name alone.** A copy under another name would escape the rule.
- **One table with its own check in its select policy, or a `security definer` function.** The first holds only by the
  order in which PostgreSQL evaluates a condition; the second is excluded by ADR-ARCH-032 decision 4.
- **Permissions in the access token.** A withdrawal would wait for it to end, and the policies could not rely on it.
- **The check in the API only, or in the policies only.** Alone, an endpoint that forgets it has nothing behind it; alone, a
  policy cannot tell two acts on one row apart, nor give the reason.
- **A copy of the rights in each module, fed by events.** A withdrawn right would last until the event is consumed.
- **404 for a missing permission.** The person already sees the target, and a device needs the true reason to show it.
- **Reading by workspace for good** (the design's proposal). The maintainer refused it: findings hold photographs, accidents and
  remarks about employees.
- **BP-010 before the first site.** It delays the site for a screen, while the founder is the only person present.
- **BP-010 after the pilot** (the design's proposal). The maintainer moved it before.
- **« Only the owner creates a site », written in the code for #167.** It would be undone at the first invitation.
- **The limit as a permission that disappears once reached.** The person would be told they may not, when the subscription
  is the reason.
