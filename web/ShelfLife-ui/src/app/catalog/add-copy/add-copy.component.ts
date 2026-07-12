import { Component, inject, signal, OnInit } from '@angular/core';
import { FormBuilder, Validators, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { CatalogService } from '../catalog.service';
import { AuthService } from '../../shared/services/auth.service';

@Component({
  selector: 'app-add-copy',
  standalone: true,
  imports: [
    ReactiveFormsModule,
    MatCardModule,
    MatFormFieldModule,
    MatInputModule,
    MatButtonModule,
    MatIconModule,
    MatProgressSpinnerModule,
  ],
  templateUrl: './add-copy.component.html',
})
export class AddCopyComponent implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly catalog = inject(CatalogService);
  private readonly route = inject(ActivatedRoute);
  readonly auth = inject(AuthService);

  readonly form = this.fb.nonNullable.group({
    bookTitleId: ['', [Validators.required]],
    barcode: ['', [Validators.required, Validators.minLength(1)]],
  });

  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly result = signal<{ copyId: string } | null>(null);
  readonly prefilledTitle = signal<string | null>(null);

  ngOnInit(): void {
    // Pre-fill from the Search Books "Add Copy" action so the librarian
    // never has to know or type the Book Title ID (UUID) by hand.
    const params = this.route.snapshot.queryParamMap;
    const bookTitleId = params.get('bookTitleId');
    const title = params.get('title');
    if (bookTitleId) {
      this.form.controls.bookTitleId.setValue(bookTitleId);
    }
    if (title) {
      this.prefilledTitle.set(title);
    }
  }

  onSubmit(): void {
    if (this.form.invalid) { this.form.markAllAsTouched(); return; }
    this.loading.set(true);
    this.error.set(null);
    this.result.set(null);

    const { bookTitleId, barcode } = this.form.getRawValue();
    this.catalog.addCopy(bookTitleId.trim(), barcode.trim()).subscribe({
      next: res => {
        this.loading.set(false);
        this.result.set({ copyId: res.id });
        this.form.reset();
      },
      error: err => {
        this.loading.set(false);
        const msg = typeof err.error === 'string' ? err.error : 'Failed to add copy.';
        this.error.set(msg);
      },
    });
  }
}
