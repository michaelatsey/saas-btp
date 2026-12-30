"use client";

import { ChevronRight, LoaderCircle } from "lucide-react";
import { type FormEvent, type ReactNode, type Ref, useEffect, useId, useImperativeHandle, useLayoutEffect, useRef } from "react";

import { useTitleFocus } from "@/components/page-title";
import { ShownText } from "@/components/shown-text";
import { StatusMessage } from "@/components/status-message";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { MAX_NAME_LENGTH, measureName } from "@/lib/declared-name";
import { cn } from "@/lib/utils";

/** What the founder typed. */
export type Names = {
  company: string;
  /** The first workspace's own name, once its field was edited, emptied included; until then it takes the company's. */
  workspace?: string;
  /** Whether its field is shown. */
  changing: boolean;
};

export const NO_NAMES: Names = { company: "", changing: false };

/** What is wrong with each name, in a sentence, and the field that the focus goes to, just after a check only. */
export type NameErrors = { company?: string; workspace?: string; focus?: "company" | "workspace" };
type Name = "company" | "workspace";

/** The counter is shown from here on, before any error. */
const NEAR_LIMIT = MAX_NAME_LENGTH - 20;

const MISSING: Record<Name, string> = { company: "Écrivez le nom de votre entreprise.", workspace: "Écrivez le nom sous lequel ranger vos chantiers." };

/** What is wrong with a name (BP001-R7), if anything is. */
export function nameError(name: Name, text: string): string | undefined {
  const { defect, length } = measureName(text);
  if (defect === "missing") return MISSING[name];
  return defect === "too-long" ? `Ce nom a ${length} caractères. Le maximum est de ${MAX_NAME_LENGTH}.` : undefined;
}

/**
 * How the form is. The names can be changed while `editing` alone (BP-001 TSK-1). The same request can go again from
 * `unconfirmed`, `contact` and `interrupted`, whose next reference is still to be asked; from `ended` and `defect`, none can.
 */
export type FormState = "editing" | "sending" | "unconfirmed" | "contact" | "interrupted" | "ended" | "defect";

/** What each answer means. None says that no company exists: a refusal does not tell it of an earlier request. */
const TOLD: Partial<Record<FormState, string>> = {
  unconfirmed: "Nous ne savons pas encore si votre entreprise est créée. Renvoyez la même demande : elle ne sera pas créée deux fois.",
  contact: "Votre numéro de téléphone ou votre adresse e-mail doit d'abord être confirmé. Confirmez-le, puis réessayez : ce que vous avez écrit ici est gardé.",
  interrupted: "La création de votre entreprise n'est pas terminée. Réessayez dans un instant : ce que vous avez écrit ici est gardé.",
  ended: "Votre session est terminée. Connectez-vous à nouveau pour créer votre entreprise. Si vous vous connectez depuis cette page, vous devrez écrire à nouveau son nom.",
  defect: "Votre demande n'a pas été acceptée, et la renvoyer n'y changerait rien. Pour recommencer, rechargez cette page : si votre entreprise existe déjà, elle s'affichera.",
};

type FieldProps = {
  ref: Ref<HTMLInputElement>;
  id: string;
  value: string;
  onChange: (value: string) => void;
  error?: string;
  help?: string;
  example?: string;
  readOnly: boolean;
  className: string;
};

/** A name's field. What it holds leaves the document with the page, which Next.js may keep there, hidden. */
function NameField({ ref, id, value, onChange, error, help, example, readOnly, className }: FieldProps) {
  const input = useRef<HTMLInputElement>(null);
  useImperativeHandle(ref, () => input.current!);
  useLayoutEffect(() => {
    const element = input.current!;
    return () => {
      element.value = "";
      element.removeAttribute("value");
    };
  }, []);
  const { length } = measureName(value);
  const counted = length >= NEAR_LIMIT;
  const told = [error && `${id}-error`, help && `${id}-help`, counted && `${id}-count`].filter(Boolean).join(" ");
  return (
    <div className="flex flex-col gap-2">
      <Input
        ref={input}
        id={id}
        type="text"
        autoComplete="off"
        spellCheck={false}
        placeholder={example}
        value={value}
        readOnly={readOnly}
        onChange={(event) => onChange(event.target.value)}
        aria-invalid={error !== undefined}
        aria-describedby={told || undefined}
        className={cn(
          "h-11 rounded-[10px] bg-card px-4 font-medium focus-visible:ring-ring aria-invalid:ring-0 aria-invalid:focus-visible:border-destructive aria-invalid:focus-visible:ring-3 aria-invalid:focus-visible:ring-ring motion-reduce:transition-none dark:bg-card dark:aria-invalid:border-destructive dark:aria-invalid:focus-visible:ring-ring",
          className,
        )}
      />
      {(error || counted) && (
        <div className="flex justify-between gap-4 text-sm">
          <p id={`${id}-error`} role="alert" className="text-destructive">
            {error}
          </p>
          {counted && (
            <p id={`${id}-count`} data-count="" className={cn("shrink-0 tabular-nums", length > MAX_NAME_LENGTH ? "text-destructive" : "text-muted-foreground")}>
              {length} / {MAX_NAME_LENGTH}
            </p>
          )}
        </div>
      )}
      {help && (
        <p id={`${id}-help`} className="text-sm text-muted-foreground">
          {help}
        </p>
      )}
    </div>
  );
}

/** An action in the middle of a text, with the look of its link: what answers the finger is taller than its line. */
function TextButton({ ref, onClick, children }: { ref?: Ref<HTMLButtonElement>; onClick: () => void; children: ReactNode }) {
  return (
    <button
      ref={ref}
      type="button"
      onClick={onClick}
      className="relative cursor-pointer rounded-sm text-sm font-medium text-foreground underline underline-offset-4 outline-none after:absolute after:inset-x-0 after:-inset-y-1 focus-visible:ring-3 focus-visible:ring-ring"
    >
      {children}
    </button>
  );
}

type Props = {
  names: Names;
  onNames: (names: Names) => void;
  errors: NameErrors;
  state: FormState;
  onSubmit: () => void;
  /** The way to sign in, once the session is over. */
  signIn: ReactNode;
};

/** The one thing asked: the company's name, and under it the first workspace's, which takes it until it is changed (BP-001 TSK-1). */
export function FoundingForm({ names, onNames, errors, state, onSubmit, signIn }: Props) {
  const id = useId();
  const title = useTitleFocus();
  const company = useRef<HTMLInputElement>(null);
  const workspace = useRef<HTMLInputElement>(null);
  const change = useRef<HTMLButtonElement>(null);
  const editing = state === "editing";
  const sending = state === "sending";
  const told = TOLD[state];
  const stopped = state === "ended" || state === "defect";
  const message = useRef<HTMLDivElement>(null);

  // The button pressed is gone: the focus goes to what is said in its place.
  useEffect(() => {
    if (stopped && document.activeElement === document.body) message.current?.focus();
  }, [stopped]);

  useEffect(() => {
    if (errors.focus) (errors.focus === "company" ? company : workspace).current?.focus();
  }, [errors]);

  // The button pressed gives its place to a field, or the reverse: the focus goes there.
  const { changing } = names;
  const was = useRef(changing);
  useEffect(() => {
    if (was.current === changing) return;
    was.current = changing;
    if (document.activeElement === document.body) (changing ? workspace.current : change.current)?.focus();
  }, [changing]);

  function submit(event: FormEvent) {
    event.preventDefault();
    if (!sending) onSubmit();
  }

  return (
    <form noValidate onSubmit={submit} className="flex w-full flex-col gap-6">
      <div className="flex flex-col gap-3">
        <p className="text-sm font-medium text-muted-foreground">Bienvenue</p>
        <h1 ref={title} tabIndex={-1} className="font-heading text-[1.75rem] leading-[1.12] font-semibold tracking-[-0.02em] text-balance outline-none lg:text-[2.125rem]">
          Comment s&apos;appelle <br />
          votre entreprise ?
        </h1>
      </div>

      <div className="flex flex-col gap-2">
        <label htmlFor={`${id}-company`} className="text-sm font-medium">
          Nom de l&apos;entreprise
        </label>
        <NameField
          ref={company}
          id={`${id}-company`}
          value={names.company}
          onChange={(value) => onNames({ ...names, company: value })}
          error={errors.company}
          example="Yao Bâtiment"
          readOnly={!editing}
          className="text-xl md:text-xl lg:h-14"
        />
        {!changing && (
          <p className="text-sm wrap-anywhere text-muted-foreground">
            Vos chantiers seront rangés sous{" "}
            <strong className="font-semibold text-foreground">
              <ShownText>{measureName(names.company).trimmed || "le nom de l'entreprise"}</ShownText>
            </strong>
            . {editing && <TextButton ref={change} onClick={() => onNames({ ...names, changing: true })}>Changer</TextButton>}
          </p>
        )}
      </div>

      {changing && (
        <div className="flex flex-col gap-2">
          <label htmlFor={`${id}-workspace`} className="text-sm font-medium">
            Vos chantiers seront rangés sous
          </label>
          <NameField
            ref={workspace}
            id={`${id}-workspace`}
            value={names.workspace ?? names.company}
            onChange={(value) => onNames({ ...names, workspace: value })}
            error={errors.workspace}
            help="Une agence ou une ville, si vous en avez plusieurs."
            readOnly={!editing}
            className="text-base md:text-base"
          />
          {editing && (
            <div>
              <TextButton onClick={() => onNames({ company: names.company, changing: false })}>Reprendre le nom de l&apos;entreprise</TextButton>
            </div>
          )}
        </div>
      )}

      {told && (
        <div key={state} ref={message} role="alert" tabIndex={-1} className="outline-none">
          <StatusMessage>{told}</StatusMessage>
        </div>
      )}

      <div className="flex flex-col gap-4">
        {state === "ended" && signIn}
        {!stopped && (
          <Button type="submit" aria-busy={sending} className="h-11 w-full rounded-[10px] text-base lg:h-13">
            {told ? "Réessayer" : "Créer mon entreprise"}
            {sending ? (
              <LoaderCircle aria-hidden="true" data-icon="inline-end" className="animate-spin motion-reduce:animate-none" />
            ) : (
              <ChevronRight aria-hidden="true" data-icon="inline-end" />
            )}
          </Button>
        )}
        <p className="text-[0.8125rem] text-muted-foreground">
          Votre entreprise utilise déjà Rocelis ? Ne la créez pas une seconde fois : demandez une invitation à son responsable.
        </p>
      </div>
    </form>
  );
}
