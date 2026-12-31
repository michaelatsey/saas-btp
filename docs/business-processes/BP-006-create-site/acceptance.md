---
id: BP-006-acceptance
status: validated
validated_by: michaelatsey
validated_on: 2026-12-31
applies: [BP-006, INV-SITE-01, INV-SITE-02, INV-SITE-03, INV-ACCESS-05, INV-ACCESS-09, INV-ACCESS-12, INV-ACCESS-14, INV-ACCESS-18]
---

# BP-006 — Acceptance

Each scenario states an observable outcome, never the mechanism that produces it. Its identifier is
carried by the name of every test that covers it. What guarantees each scenario in production is
named in `contract.md`.

Unless a scenario says otherwise, the person is signed in, connected, has one workspace, that of
« Kouassi BTP », and may create a site there.

## Creating and finding

**BP006-AC-01 — The founder creates their first site**
- Given the founder of « Kouassi BTP », which has only a name on the platform and no site
- When they open « Chantiers »
- Then they read that there is no site yet, and are offered to create one
- When they ask to create one
- Then the name is the only thing asked, and the page shows that the site will be created in
  « Kouassi BTP »
- And no other fact about the company, and no second proof of who they are, is asked
- When they create « Villa Cocody »
- Then one site exists in the workspace, « Villa Cocody », « En cours », with this founder as its
  creator and the moment of its creation
- And it is in the list, and its page opens from there
- And nothing presents it as incomplete, and no building, place or safety work exists for it
- And nowhere have they read « espace » or « espace de travail »
- Given a founder whose company was founded before roles existed
- Then the same holds, with nothing to set first

**BP006-AC-02 — Another site is created on purpose**
- Given the site « Villa Cocody »
- When the same person starts a new creation and creates « Entrepôt Yopougon »
- Then two sites exist, each in the list with its own page
- And « Villa Cocody » is unchanged

**BP006-AC-03 — Coming back to find a site**
- Given a person who reads the sites « Villa Cocody » and « Entrepôt Yopougon »
- When they come back later and open « Chantiers »
- Then both are there, each with its name and the day and time of its creation
- When they open « Villa Cocody »
- Then its page shows its name, « En cours » and the date of its creation, and nothing of the other
  site
- And neither the list nor the page offers to rename or to remove a site

**BP006-AC-04 — What a site says of its creator**
- Given a site read by its creator and by another person
- When its creator opens its page
- Then they read the date of the creation, with « par vous »
- When the other person opens it
- Then they read the date alone, and no phone number or e-mail address of the creator

**BP006-AC-05 — The sites or the rights could not be read**
- Given a person whose sites could not be read
- When they open « Chantiers », or the page of a site
- Then they are told that it is unavailable, and can try again
- And they are told neither that there is no site, nor that a creation failed
- Given a person whose sites were read, but not what they may do
- When they open « Chantiers »
- Then their sites are shown, or that there is none yet, and in both cases creating is not offered

**BP006-AC-06 — A person who has several companies**
- Given a person who may create a site in « Kouassi BTP » and in « Kouassi Maintenance », each with
  sites
- When they open « Chantiers » in « Kouassi BTP »
- Then it holds the sites of « Kouassi BTP » that they read, and none of « Kouassi Maintenance »
- When they go to « Kouassi Maintenance », without signing out, and ask to create a site there
- Then the name is the only thing asked, and the page shows « Kouassi Maintenance » before the
  creation
- When they create the site
- Then it exists in « Kouassi Maintenance » only, and it is in that company's « Chantiers » and not in
  the other's
- And opening « Kouassi BTP » meanwhile on another page changes nothing of where it goes
- When they type a name and go to the other company without creating the site
- Then no site exists from it, and the name is not there, nor in the first company when they come back
- When they open a site of « Kouassi Maintenance » as a site of « Kouassi BTP »
- Then the answer is the one given for a site that does not exist, and it does not name the right
  company
- When their sites were read, but not which company each belongs to
- Then « Chantiers » shows the sites that they read, says that it cannot tell which ones are of this
  company, and does not offer to create one
- And the page of a site that they read is shown, and says that its company could not be verified
- And when two companies of a person have the same name, the name of their workspace is shown beside
  it wherever the two must be told apart; when these are the same too, the date of creation is added,
  « Créée le 30/12/2026 à 14:05 », in the browser's time zone, without the word « espace »; and when
  they still cannot be told apart, or when that name or that date is missing, « Réf. » and the end of
  the company's own reference, or the whole of it if the ends are the same too, so that no two
  companies are ever shown alike

## The name

**BP006-AC-07 — A name that is missing or too long**
- Given a person who gives an empty name, one made only of white space, or one that is one character
  longer than rule BP006-R4 allows
- When they try to create the site
- Then they are told whether the name is missing or too long, and what they typed is still there
- And no site exists from it, under a shortened name included
- Given a name with white space before and after it that, once this is removed, has exactly the
  length allowed
- When they create the site
- Then it exists under that name, without that white space and otherwise unchanged

**BP006-AC-08 — A site that the person reads already has this name**
- Given the site « Résidence du Parc », which the person reads
- When they try to create « Residence du parc »
- Then they are warned that this site exists, and nothing is created
- When they choose to open it
- Then they are on the page of « Résidence du Parc », presented as a site that existed already, and
  no other site exists
- When they confirm instead that they want another one
- Then a second, separate site « Residence du parc » exists, and the list tells the two apart by the
  day and time of their creation
- And « Résidence du Parc » keeps its name, its page, its creator and its date

**BP006-AC-09 — A site that the person does not read has this name**
- Given a site « Villa Cocody » that the person does not read, in another company or in their own
  workspace, or that they read in another company of theirs
- When they create « Villa Cocody »
- Then the site is created without a warning or a delay, and nothing in the creation tells them of
  the other one
- And neither site shows anything of the other, and the other one is unchanged

**BP006-AC-10 — Two people give the same name at the same moment**
- Given two people who may create a site in the same workspace
- When both create « Villa Cocody » at the same moment, and one who is warned confirms
- Then exactly two separate sites exist, each with its own creator

## Repetition and interruption

**BP006-AC-11 — No connection before the creation is sent**
- Given a person who has typed « Villa Cocody », and whose connection is lost
- When they press « Créer »
- Then they are told that creating a site needs a connection, and that nothing was created
- And the name is still there, and no site is shown as created
- When the connection returns
- Then no site is created by itself
- When they press « Créer » again from that page
- Then the site is created

**BP006-AC-12 — The creation was sent and no answer came**
- Given a creation of « Villa Cocody » that was sent and got no answer
- Then the person is told that the result is not known, not that it was refused nor that nothing was
  created
- And the page does not send it again by itself, and its name cannot be changed there
- When they send it again, and the site had been created
- Then they are given that site, with its first date, without a warning about its name, and no
  second site exists
- When they send it again, and the site had not been created
- Then the site is created, once
- When they send it again, and the connection is absent or the creation is refused
- Then they are not told that no site exists

**BP006-AC-13 — The same creation sent twice at the same moment**
- Given one creation
- When it is sent twice at the same moment
- Then exactly one site exists, and both sendings are answered with that site

**BP006-AC-14 — Leaving a creation**
- Given a person who has typed a name and sent nothing
- When they leave the page
- Then no site exists from it, and the name is gone
- Given a creation of « Villa Cocody » that is under way or got no answer
- When the person leaves the page
- Then they are told that the site may still appear in the list, and not that the creation is
  cancelled
- And if it was created, it is in the list when they come back
- When they then start a new creation under the name « Villa Riviera »
- Then this one is separate: it gives its own site, whatever became of the first

**BP006-AC-15 — A creation sent again with something else in it**
- Given a creation that gave the site « Villa Cocody »
- When its author sends it again with the name « Villa Riviera »
- Then they are given « Villa Cocody », and can see that it is not the name last sent
- And nothing says that « Villa Riviera » was created
- When its author sends it again with another workspace of theirs, under the same name
- Then they are given « Villa Cocody », in the workspace where it was created
- And in both cases no other site exists in either workspace, and the name, the workspace, the
  state, the creator and the date of the site are unchanged

**BP006-AC-16 — The session ends while the name is being typed**
- Given a person who is typing a name, and whose session has ended
- When they press « Créer »
- Then no site is created, and they are asked to sign in again, not told that they lack a right
- When they have signed in again
- Then they type the name again, and create the site

**BP006-AC-17 — Several people use the same browser**
- Given a creation begun by a first person, sent or not
- When a second person signs in on the same browser
- Then the creation is not sent under the second person
- And the second person is given neither the name typed, nor the answer to the creation
- And, once the workspaces were read, their list holds every site of the company they are in that they
  read themselves, one that the first person reads too included, and no other; when they could not be
  read, BP006-AC-06 says what it holds
- And if the first person's creation had given a site, that person remains its creator

## Refusals and misuse

**BP006-AC-18 — The role does not allow creating a site**
- Given a person who takes part in the workspace with a role that does not allow creating a site,
  who has the function « chef de chantier » there and may create a site in another company
- When they open « Chantiers » in the company of this workspace
- Then creating is not offered there, whether it has sites that they read or none
- When a creation is sent there under them all the same
- Then it is refused, they are told that their role does not allow it and not that a subscription is
  the reason
- And no site exists from it, and they still read the same sites, unchanged

**BP006-AC-19 — What the person may do cannot be established**
- Given a person whose rights the platform cannot establish at this moment
- When a creation is sent under them
- Then it is refused, and no site exists from it
- And they are not told that their role does not allow it
- And the sites that exist already are unchanged

**BP006-AC-20 — No access to the workspace**
- Given a person who has no access to a workspace: the owner of the company, a person with a role in
  it, or a stranger who knows its reference
- When a creation is sent there under them
- Then the answer is the one given for a workspace that does not exist, and no site exists from it
- And the sites of that workspace are unchanged, and so is what the person may do in the workspaces
  where they have access

**BP006-AC-21 — The right is withdrawn meanwhile**
- Given a page that offers creating a site, opened while the person had the right
- When the right is withdrawn, and the person then sends a creation that has given no site, for the
  first time or again
- Then it is refused, and no site exists from it
- When a creation was sent while the person had the right, and the withdrawal takes effect before
  the site exists
- Then it is refused in the same way, and no site exists from it
- And in both cases a person who still takes part in the workspace is told that their role does not
  allow it, and one who no longer does gets the answer given for a workspace that does not exist
- When the site exists before the withdrawal takes effect
- Then it is still there, with its creator and its date
- And sending its creation again creates no other site and changes nothing of it

**BP006-AC-22 — A former creator comes back through their creation**
- Given a person who created « Villa Cocody » and no longer has an access to its workspace
- When they send that creation again, or open the page of the site
- Then the answer is the one given for something that does not exist, without the name nor the state
  of the site
- And the site is unchanged, and no other one exists
- Given a person who created « Villa Cocody » without receiving the answer, still takes part in the
  workspace, and no longer reads that site
- When they send that creation again
- Then no other site exists from it, the site is unchanged, and they learn neither its name nor its
  state
- And in both cases the answer does not confirm that the site exists, and does not lead them to send
  it as a new creation

**BP006-AC-23 — A creation names another creator or another date**
- Given a signed-in person, and a creation that names somebody else as its creator or gives a date
  of creation
- When it is sent under the signed-in person
- Then any site that results has the signed-in person as its creator and the real moment of its
  creation
- And when the signed-in person may not create a site there, none is created, whatever the person
  named may do
- And the sites that exist already are unchanged, their creators and their dates included

**BP006-AC-24 — A person uses the reference of somebody else's site**
- Given a site of a company to which the person has no access
- When they open it, knowing its reference
- Then the answer is the one given for a site that does not exist
- When they send, in their own workspace, a creation that has the reference of that site
- Then it is refused, and they learn only that the reference is in use
- And no site is added to either workspace, and that site is unchanged
- When they send their creation again with the new reference that it receives
- Then their own site is created, the only one added
- Given a site of their own workspace, created by somebody else, that the person reads
- When they send there a creation that has the reference of that site
- Then it is refused: they are not given that site, and learn only that the reference is in use
- And no site is added, and that site is unchanged
- When they send their creation again with the new reference that it receives
- Then their own site is created, the only one added

**BP006-AC-25 — Nobody is signed in**
- Given nobody is signed in
- When a creation is sent, or a site is opened
- Then it is refused, no site exists from it, and nothing of a site is shown
- And the sites that exist already are unchanged
