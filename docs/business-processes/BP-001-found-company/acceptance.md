---
id: BP-001-acceptance
status: validated
validated_by: michaelatsey
validated_on: 2026-12-31
applies: [BP-001, INV-ACCESS-01, INV-ACCESS-02, INV-ACCESS-03, INV-ACCESS-05, INV-ACCESS-06, INV-ACCESS-07, INV-ACCESS-08, INV-ACCESS-09]
---

# BP-001 — Acceptance

Each scenario states an observable outcome, never the mechanism that produces it. Its identifier is
carried by the name of every test that covers it. What guarantees each scenario in production is
named in `contract.md`, written after #125.

## Founding

**BP001-AC-01 — A director founds their company**
- Given a signed-in person at the required identity level, with no company
- When they found "Kouassi BTP" with a first workspace "Siège Abidjan"
- Then the company "Kouassi BTP" exists, Declared
- And it holds exactly one workspace, "Siège Abidjan"
- And the person is its owner and its only member
- And the person can enter "Siège Abidjan"

**BP001-AC-26 — What a person is shown before founding**
- Given a signed-in person with no company
- When they arrive in the web application
- Then they are invited to found one, and told that, if their company already uses Rocelis, they
  turn to the person in charge of it instead
- Given a signed-in person who has one company
- Then they arrive in it, without a choice to make
- And founding another company is offered where their companies are listed
- Given a signed-in person who has several companies
- Then opening each of them is offered first, none being chosen for them, and founding another
  company second
- Given a signed-in person whose companies could not be read
- Then they are told so, and neither told that they have none, nor led into one, nor invited to found
  one

**BP001-AC-02 — The first workspace is named after the company by default**
- Given a person describing their company "Kouassi BTP"
- When they leave the first workspace name as offered
- Then the founded company's first workspace is named "Kouassi BTP"

**BP001-AC-03 — Founding a second company**
- Given a person who already owns "Kouassi BTP"
- When they found "Kouassi Maintenance"
- Then they own both companies, each with its own first workspace
- And what they can do in "Kouassi BTP" is unchanged

**BP001-AC-04 — A member of another company founds their own**
- Given a person who belongs to "Kouassi BTP" without owning it
- When they found "Diallo Construction"
- Then they own "Diallo Construction"
- And their place in "Kouassi BTP" is unchanged

**BP001-AC-05 — The founder can enter the first workspace only**
- Given a person who has just founded "Kouassi BTP"
- When they list the workspaces they can enter
- Then the list holds exactly "Siège Abidjan" for "Kouassi BTP"

**BP001-AC-06 — The founder is the signed-in person**
- Given a signed-in person founding "Kouassi BTP"
- When the founding request names another person as founder
- Then the signed-in person is the owner, the member and the authorized person
- And the named person has no relation to "Kouassi BTP"

## Refusals

**BP001-AC-07 — A company name is required**
- Given a person describing their company with an empty company name, or one made only of spaces
- When they try to found it
- Then they are told the company name is missing
- And no company exists for them
- And what they had entered is still there

**BP001-AC-08 — A workspace name is required**
- Given a person who clears the offered first workspace name
- When they try to found the company
- Then they are told the workspace name is missing
- And no company exists for them

**BP001-AC-23 — A name cannot be too long**
- Given a person describing their company with a company name, or a first workspace name, one
  character longer than rule BP001-R7 allows
- When they try to found it
- Then they are told which name is too long
- And no company exists for them
- And what they had entered is still there
- Given a person describing their company with a company name and a first workspace name that
  have white space before and after them and, once it is removed, hold exactly as many characters
  as rule BP001-R7 allows
- When they found it
- Then the company is founded, and both names are recorded without that white space

**BP001-AC-09 — Identity level not met**
- Given a signed-in person whose contact is not confirmed
- When they try to found a company
- Then they are told their contact must be confirmed first
- And no company exists for them
- And their description is kept

**BP001-AC-10 — Identity level lost while the request waited**
- Given a request described while the founder met the identity level, then kept without connection
- And the founder no longer meets the level when the connection returns
- When the request is submitted
- Then it is refused, no company exists, and the request is kept
- When the founder raises their level and submits it again
- Then the company is founded exactly once

**BP001-AC-11 — A person who is not signed in cannot found**
- Given nobody is signed in
- When a founding request is sent
- Then it is refused and no company exists

**BP001-AC-12 — Abandoning a request**
- Given a person describing their company, with no submission under way nor left without an answer
- When they abandon it, connected or not
- Then no company exists from it and the description is gone
- And they are back where they are invited to found a company, told that the request is abandoned
- And when their companies could not be read, they are told so there too, and are invited once they
  are read

**BP001-AC-24 — Giving up after a submission without an answer**
- Given a founding request for "Kouassi BTP" submitted without an answer
- When the founder abandons it, and the company was founded
- Then the founder enters "Kouassi BTP"
- When the founder abandons it, and the company is not found
- Then the description is gone, and the founder is back where they are invited to found a company
- And they are told that the company will appear there if it was founded all the same
- And when their companies could not be read, they are told so there too, and are invited once they
  are read
- When "Kouassi BTP" is founded after that by the earlier submission
- Then the founder finds it among their companies
- And a founding they asked meanwhile, under any name, founds no second company
- When the founder abandons it, and it cannot be known whether the company exists
- Then they are told so, and nothing is submitted any more unless they resume the request

## Repetition and interruption

**BP001-AC-22 — A submitted description cannot change**
- Given a founding request for "Kouassi BTP" submitted without an answer
- When the founder tries to change the company name
- Then the change is not accepted while the request is pending
- And to found under another name, they abandon the request and start a new one

**BP001-AC-13 — Pressing "Found" twice**
- Given a person who submits their founding request
- When the same request is submitted a second time
- Then exactly one company exists
- And both submissions answer with that company

**BP001-AC-14 — Two identical submissions at the same moment**
- Given one founding request
- When it is submitted twice at the same moment
- Then exactly one company exists
- And both submissions answer with that company

**BP001-AC-15 — The answer is lost after the company was founded**
- Given a founding request that was founded, but whose answer never reached the founder
- When the founder submits the same request again
- Then they receive the company that was founded
- And no second company exists

**BP001-AC-16 — No connection when founding**
- Given a person describing their company, whose connection is lost while the page is open
- When they ask to found it
- Then they are told the founding will happen once connected
- And their description is still there
- When the page, still open, goes out of view and is looked at again, still offline
- Then the names are not shown until the platform has confirmed that the same person is signed in
- When the connection returns
- Then the names are shown again, and the company is founded exactly once, without another gesture
- Given the same request, whose page is closed before the platform received it
- When the person opens the founding page again, connected
- Then no company exists from it, and they type the name again
- Given a request that the platform received and founded, whose page was closed before the answer
- When the person comes back, connected
- Then they find the company that was founded

**BP001-AC-17 — A failure leaves nothing behind**
- Given a founding that fails before it completes
- Then no company, workspace, ownership, membership or access exists from it
- And if the person had no profile before, they still have none
- And their account is unaffected
- And submitting the same request again founds the company

**BP001-AC-18 — A kept request stays with its author**
- Given a request kept in an open page, on a shared phone, by a first person
- When a second person signs in on that phone
- Then the request is not submitted, and the page stops showing its names as soon as it notices,
  which can wait for the connection when the page stayed in view
- And no answer to the first person's request is shown to the second person
- When the first person signs in again
- Then their description is gone, or, when that page noticed neither the sign-out nor the second
  person, whether it was in view or not, still there for them only
- And they find the company if the platform had founded it
- Given a request kept in an open page by a person who signs out
- Then the description is gone, or, when that page did not notice, hidden from everyone but its author

**BP001-AC-25 — One founding at a time**
- Given a person with no company, who opens the founding page twice
- When they found "Kouassi BTP" from one page and "Kouassi Maintenance" from the other
- Then exactly one company exists
- And the page whose name was not founded says which company exists and which name was not founded
- And it offers to found another company
- Given a person whose company was founded by a request they believed lost
- When they ask to found a company, from a page that did not show it
- Then they are shown that company before any description
- When they then choose to found another company
- Then a second company is founded only from that choice

## Isolation

**BP001-AC-19 — Two founders declare the same name**
- Given "Kouassi BTP" founded by one person
- When another person founds "Kouassi BTP"
- Then two separate companies exist
- And neither person sees the other's company

**BP001-AC-20 — A founded company is invisible to others**
- Given "Kouassi BTP" just founded by one person
- Then another signed-in person cannot see it, its workspace, or who owns it, even knowing its
  reference

**BP001-AC-21 — A request cannot claim someone else's company**
- Given "Kouassi BTP" founded by one person
- When another person submits a founding request whose company reference is that of "Kouassi BTP",
  the platform having given them that reference, or the request not coming from the founding page
- Then it is refused, telling them only that the reference is in use
- And nothing about "Kouassi BTP" is revealed to them
- And "Kouassi BTP" is unchanged
- And when their request is submitted again with a new reference, their own company is founded
- And the same holds for a person who belongs to "Kouassi BTP" without owning it
- Given the founding page, where the platform gives each founder their reference (BP001-R8)
- When a request is sent from it with a reference that is neither one given to that person nor a
  company of theirs
- Then it is refused, with the same answer whether or not that reference identifies a company
- And nothing is founded, and it is not submitted again by itself
