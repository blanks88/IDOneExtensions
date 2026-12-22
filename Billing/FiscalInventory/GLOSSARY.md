# Inventario fiscal de ALUSA

| Término | Significado en facturación |
|---|---|
| Inventory batch (lote) | Consulta para un RFC, un periodo de emisión de 2026, un rol y una clase de descarga. Se conserva el folio SAT para poder reanudarla. |
| Rol | Emitido si ALUSA es el emisor, recibido si es el receptor. |
| Tipo de comprobante | I para ingresos y E para egresos desde la perspectiva del emisor. |
| Estado fiscal | Vigente o cancelado según los metadatos del SAT en la fecha de la consulta. |
| Paquete | ZIP identificado por el SAT que contiene metadatos o XML. |
| Diferencia | Resultado del cruce por RFC, rol y UUID. La fecha de emisión y el alta local tienen significados distintos. |
