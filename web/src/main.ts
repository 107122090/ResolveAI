import { Component, inject, provideZonelessChangeDetection, signal } from '@angular/core';
import { HttpClient, provideHttpClient } from '@angular/common/http';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { bootstrapApplication } from '@angular/platform-browser';
import { firstValueFrom } from 'rxjs';

interface Source { id: string; title: string; text: string }
interface Analysis { category: string; priority: string; draft: string; mode: string; sources: Source[] }
interface Ticket {
  id: string; subject: string; description: string; status: string; version: number;
  analysis: Analysis | null; reply: string | null; resolution: string | null; createdAt: string;
  history: { event: string; note: string | null; at: string }[];
}
@Component({ selector: 'resolve-app', imports: [FormsModule, DatePipe], templateUrl: './app.html' })
class AppComponent {
  private http = inject(HttpClient);
  tickets = signal<Ticket[]>([]);
  current = signal<Ticket | null>(null);
  busy = signal(false);
  error = signal('');
  subject = '';
  description = '';
  reply = '';
  note = '';
  constructor() { void this.refresh(); }
  async refresh() {
    await this.run(async () => {
      const rows = await firstValueFrom(this.http.get<Ticket[]>('/api/tickets'));
      this.tickets.set(rows);
      const selected = rows.find(row => row.id === this.current()?.id) ?? rows[0];
      if (selected) this.select(selected);
      else this.current.set(null);
    });
  }
  select(ticket: Ticket) {
    this.current.set(ticket);
    this.reply = ticket.reply ?? ticket.analysis?.draft ?? '';
    this.note = '';
  }
  example() {
    this.subject = 'Payment failed but my account was debited';
    this.description = 'My subscription payment failed this morning, but I can see a debit. Should I try again?';
  }
  async create() {
    await this.run(async () => {
      this.replace(await firstValueFrom(this.http.post<Ticket>('/api/tickets', {subject: this.subject, description: this.description})));
      this.subject = ''; this.description = '';
    });
  }
  async analyze(ticket: Ticket) {
    await this.run(async () => this.replace(await firstValueFrom(
      this.http.post<Ticket>('/api/tickets/' + ticket.id + '/analyze', {}))));
  }
  async review(ticket: Ticket, action: string) {
    await this.run(async () => this.replace(await firstValueFrom(this.http.post<Ticket>(
      '/api/tickets/' + ticket.id + '/review', { action, reply: this.reply, note: this.note, version: ticket.version }))));
  }
  private replace(ticket: Ticket) {
    const existing = this.tickets();
    this.tickets.set(existing.some(row => row.id === ticket.id)
      ? existing.map(row => row.id === ticket.id ? ticket : row) : [ticket, ...existing]);
    this.select(ticket);
  }
  private async run(work: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true); this.error.set('');
    try { await work(); }
    catch (caught) {
      const e = caught as { error?: { error?: string; detail?: string } };
      this.error.set(e.error?.error ?? e.error?.detail ?? 'Could not reach the service. Try refreshing the queue.');
    } finally { this.busy.set(false); }
  }
}
bootstrapApplication(AppComponent, {providers: [provideZonelessChangeDetection(), provideHttpClient()]})
  .catch(console.error);
