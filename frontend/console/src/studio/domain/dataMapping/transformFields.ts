// File: transformFields.ts
// Parses the "Fields" text of a transform.set node: one `name = expression` per line (blank lines and
// lines starting with # are ignored). Mirror of NodeBindings.TryParseTransformFields in the Agent Runner.

/** One parsed field. */
export interface TransformField {
  readonly name: string;
  readonly expression: string;
}

/** Mirrors NodeBindings.MaxTransformFields. */
export const MAX_TRANSFORM_FIELDS = 50;

/** Result: parsed fields plus an error message when the text is malformed. */
export interface TransformFieldsParse {
  readonly fields: readonly TransformField[];
  readonly error: string | null;
}

/** Parses the Fields property text. */
export function parseTransformFields(text: string | undefined): TransformFieldsParse {
  const fields: TransformField[] = [];
  const seen = new Set<string>();
  const lines = (text ?? '').split('\n');

  for (let i = 0; i < lines.length; i++) {
    const line = lines[i].trim();
    if (line === '' || line.startsWith('#')) continue;

    const eq = line.indexOf('=');
    const name = eq < 0 ? '' : line.slice(0, eq).trim();
    if (eq < 0 || !/^[A-Za-z_][A-Za-z0-9_]*$/.test(name)) {
      return { fields, error: `Line ${i + 1}: expected 'name = value' where name uses letters, digits and underscores.` };
    }
    if (seen.has(name)) {
      return { fields, error: `Line ${i + 1}: field '${name}' is defined more than once.` };
    }
    seen.add(name);
    fields.push({ name, expression: line.slice(eq + 1).trim() });
    if (fields.length > MAX_TRANSFORM_FIELDS) {
      return { fields, error: `A transform node may define at most ${MAX_TRANSFORM_FIELDS} fields.` };
    }
  }

  return { fields, error: null };
}
