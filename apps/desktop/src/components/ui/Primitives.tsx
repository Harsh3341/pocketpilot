import type { ButtonHTMLAttributes, InputHTMLAttributes, ReactNode } from 'react';

type ButtonVariant = 'primary' | 'secondary' | 'quiet' | 'danger';

export function Button({ variant = 'secondary', className = '', type = 'button', ...props }: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: ButtonVariant }) {
  const variants: Record<ButtonVariant, string> = {
    primary: 'border-transparent bg-[var(--brand)] text-white hover:brightness-110',
    secondary: 'border-[var(--border-subtle)] bg-[var(--surface-overlay)] text-[var(--content-primary)] hover:border-[var(--brand)]',
    quiet: 'border-transparent bg-transparent text-[var(--content-secondary)] hover:bg-[var(--surface-overlay)] hover:text-[var(--content-primary)]',
    danger: 'border-rose-500/50 bg-rose-500/10 text-rose-200 hover:bg-rose-500/20',
  };

  return (
    <button
      {...props}
      type={type}
      className={`inline-flex min-h-9 items-center justify-center gap-2 rounded-md border px-3 py-2 text-sm font-medium transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)] focus-visible:ring-offset-2 focus-visible:ring-offset-[var(--surface-base)] disabled:cursor-not-allowed disabled:opacity-50 ${variants[variant]} ${className}`}
    />
  );
}

type FieldProps = Omit<InputHTMLAttributes<HTMLInputElement>, 'id'> & {
  id: string;
  label: string;
  hint?: string;
  error?: string;
};

export function Field({ id, label, hint, error, className = '', ...props }: FieldProps) {
  const hintId = hint ? `${id}-hint` : undefined;
  const errorId = error ? `${id}-error` : undefined;
  const describedBy = [props['aria-describedby'], hintId, errorId].filter(Boolean).join(' ') || undefined;

  return (
    <div className="grid gap-1.5">
      <label htmlFor={id} className="text-xs font-medium text-[var(--content-primary)]">{label}</label>
      <input
        {...props}
        id={id}
        aria-invalid={error ? true : props['aria-invalid']}
        aria-describedby={describedBy}
        className={`min-h-10 rounded-md border border-[var(--border-subtle)] bg-[var(--surface-base)] px-3 py-2 text-sm text-[var(--content-primary)] outline-none placeholder:text-[var(--content-secondary)] focus-visible:ring-2 focus-visible:ring-[var(--focus-ring)] disabled:cursor-not-allowed disabled:opacity-60 ${error ? 'border-rose-400/70' : ''} ${className}`}
      />
      {hint && <p id={hintId} className="text-xs text-[var(--content-secondary)]">{hint}</p>}
      {error && <p id={errorId} className="text-xs text-rose-300" role="alert">{error}</p>}
    </div>
  );
}

type StatusTone = 'neutral' | 'info' | 'success' | 'warning' | 'danger';

const statusTones: Record<StatusTone, string> = {
  neutral: 'border-[var(--border-subtle)] bg-[var(--surface-overlay)] text-[var(--content-secondary)]',
  info: 'border-sky-400/40 bg-sky-400/10 text-sky-200',
  success: 'border-emerald-400/40 bg-emerald-400/10 text-emerald-200',
  warning: 'border-amber-400/40 bg-amber-400/10 text-amber-100',
  danger: 'border-rose-400/40 bg-rose-400/10 text-rose-200',
};

export function StatusBadge({ status, tone = 'neutral', className = '' }: { status: string; tone?: StatusTone; className?: string }) {
  return <span className={`inline-flex min-h-6 items-center rounded-full border px-2 text-[11px] font-medium ${statusTones[tone]} ${className}`}>{status}</span>;
}

export function EmptyState({ icon, title, description, action, className = '' }: { icon?: ReactNode; title: string; description: string; action?: ReactNode; className?: string }) {
  return (
    <div className={`flex flex-col items-center justify-center rounded-xl border border-dashed border-[var(--border-subtle)] px-5 py-12 text-center ${className}`}>
      {icon && <div aria-hidden="true" className="mb-3 text-[var(--content-secondary)]">{icon}</div>}
      <h3 className="text-sm font-semibold text-[var(--content-primary)]">{title}</h3>
      <p className="mt-1 max-w-sm text-xs leading-relaxed text-[var(--content-secondary)]">{description}</p>
      {action && <div className="mt-4">{action}</div>}
    </div>
  );
}

export function Panel({ title, description, actions, children, className = '', contentClassName = '' }: { title: string; description?: string; actions?: ReactNode; children: ReactNode; className?: string; contentClassName?: string }) {
  return (
    <section className={`flex min-h-0 flex-col overflow-hidden rounded-xl border border-[var(--border-subtle)] bg-[var(--surface-raised)] ${className}`}>
      <header className="flex shrink-0 items-start justify-between gap-4 border-b border-[var(--border-subtle)] px-4 py-3 sm:px-5">
        <div className="min-w-0">
          <h2 className="text-sm font-semibold text-[var(--content-primary)]">{title}</h2>
          {description && <p className="mt-1 max-w-3xl text-xs leading-relaxed text-[var(--content-secondary)]">{description}</p>}
        </div>
        {actions && <div className="shrink-0">{actions}</div>}
      </header>
      <div className={`min-h-0 flex-1 ${contentClassName}`}>{children}</div>
    </section>
  );
}
