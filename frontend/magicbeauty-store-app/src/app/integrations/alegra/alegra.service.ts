import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, map, of } from 'rxjs';

import { environment } from '../../../environments/environment';

/*
 * Integración con Alegra (desmontable). Todo lo de Alegra en el frontend vive en
 * esta carpeta; para retirarla basta con borrarla y quitar <app-alegra-sync-button>
 * de la pantalla de productos.
 */

export type AlegraSyncIssueKind = 'skipped' | 'error' | 'warning';

export interface AlegraSyncIssue {
  kind: AlegraSyncIssueKind;
  reference?: string | null;
  name?: string | null;
  message: string;
}

export interface AlegraPriceStats {
  priceTypeCode: string;
  priceTypeName: string;
  /** Id de la lista de Alegra que alimenta este tipo de precio. */
  priceListId: number;
  updated: number;
  created: number;
  /** Productos sin precio en esa lista: se conservó el de la tienda. */
  missing: number;
}

export interface AlegraSyncResult {
  total: number;
  created: number;
  updated: number;
  unchanged: number;
  /** Productos existentes asociados por primera vez a su ítem de Alegra (por referencia). */
  linked: number;
  skipped: number;
  failed: number;
  /** Productos sin imagen principal que recibieron la foto de Alegra. */
  imagesImported?: number;
  /** Fotos cambiadas por la de Alegra: porque allí cambió o porque la anterior no venía de Alegra. */
  imagesReplaced?: number;
  /** Fotos quitadas por ser de otro producto, cuando en Alegra no hay foto. */
  imagesRemoved?: number;
  /** Productos cuya marca cambió según el final de su nombre en Alegra. */
  brandsUpdated?: number;
  /** Productos que siguen sin imagen principal (el motivo va en issues). */
  productsWithoutImage?: number;
  /** Precios por cada tipo de precio mapeado a una lista de Alegra. */
  prices?: AlegraPriceStats[];
  /** Productos a los que Alegra no les trae precio en alguna lista mapeada. */
  productsMissingPrices?: number;
  startedAt: string;
  finishedAt: string;
  issues: AlegraSyncIssue[];
}

@Injectable({ providedIn: 'root' })
export class AlegraService {
  private readonly http = inject(HttpClient);
  private readonly apiUrl = `${environment.apiBaseUrl}/integrations/alegra`;

  /** Si la integración está activa y configurada. Ante cualquier error se asume que no. */
  isEnabled(): Observable<boolean> {
    return this.http.get<{ enabled: boolean }>(`${this.apiUrl}/status`).pipe(
      map((status) => status.enabled === true),
      catchError(() => of(false)),
    );
  }

  /** Actualiza (o crea) los productos de la tienda con los ítems de Alegra. */
  syncProducts(): Observable<AlegraSyncResult> {
    return this.http.post<AlegraSyncResult>(`${this.apiUrl}/products/sync`, {});
  }
}
