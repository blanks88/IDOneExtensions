# Conciliación fiscal de 2026

El módulo descarga CFDI de ingreso y egreso en los que ALUSA es emisor o receptor. Guarda los folios y los ZIP originales en PostgreSQL. Al completar el corte genera un CSV que abre en Excel y permite exportar los XML dentro de sus paquetes originales. El SAT filtra por fecha de emisión. IDOne utiliza la fecha de alta de la factura, movimiento o comprobante y también busca los UUID conocidos fuera del periodo local.

## Configuración

| Variable | Valor |
|---|---|
| `SAT_INVENTORY_RFC` | RFC de la empresa en IDOne y de la e.firma. |
| `SAT_EFIRMA_CERT_PATH` | Ruta al certificado DER `.cer` de e.firma, montado como secreto. |
| `SAT_EFIRMA_KEY_PATH` | Ruta a su llave privada cifrada `.key`. |
| `SAT_EFIRMA_PASSWORD_FILE` | Archivo secreto de una línea con la contraseña. También admite la etiqueta «Contraseña FIEL: » y líneas vacías alrededor. |
| `SAT_INVENTORY_CONNECTION_STRING` | Cadena Npgsql para la base del inventario. La migración necesita DDL. El proceso guarda folios y paquetes en esa base. |
| `ALUSA_CONNECTION_STRING` | Cadena Npgsql de IDOne para la lectura de ventas, egresos y comprobantes recibidos. |

El proceso firma localmente y se conecta a los servicios de descarga masiva del SAT por HTTPS. Use un volumen privado para el reporte y los ZIP. La restauración de los paquetes privados ItiaMX utiliza `GITHUB_PACKAGES_USER` y `GITHUB_PACKAGES_TOKEN` con permiso de lectura. Para construir la imagen desde la raíz de la solución:

```sh
docker build -f Billing/FiscalInventory/Dockerfile \
  --secret id=GITHUB_PACKAGES_USER,env=GITHUB_PACKAGES_USER \
  --secret id=GITHUB_PACKAGES_TOKEN,env=GITHUB_PACKAGES_TOKEN \
  -t idone-fiscal-inventory .
```

### Configuración en Heroku

En la app del **inventario fiscal**, configure `SAT_INVENTORY_RFC` y las tres [config vars de Heroku](https://devcenter.heroku.com/articles/config-vars) siguientes para el proceso de descarga. Introduzca los valores mediante el panel de la app o una actualización conjunta de la configuración por la Platform API.

| Variable | Contenido |
|---|---|
| `SAT_EFIRMA_CERT_BASE64` | Bytes del certificado DER codificados en Base64. |
| `SAT_EFIRMA_KEY_BASE64` | Bytes de la llave privada cifrada original, codificados en Base64. |
| `SAT_EFIRMA_PASSWORD` | Contraseña exacta de la llave, incluidos los espacios que formen parte de ella. Omita etiquetas y saltos de línea del archivo local. |

El host lee las tres variables en memoria durante la ejecución. Si se define alguna de ellas, exige el conjunto completo. Las rutas de archivos siguen disponibles para instalaciones con secretos montados. Mantenga los valores fuera de Git, argumentos de terminal, logs y capas de imagen.

Con el host publicado, ejecute `dotnet /app/Billing.FiscalInventory.Host.dll check-credential` dentro de un dyno de la app para comprobar vigencia, RFC, contraseña y correspondencia entre certificado y llave. Esta verificación funciona sin base de datos ni llamadas al SAT. Para ejecutar la sincronización configure también las dos conexiones PostgreSQL de la tabla anterior.

## Ejecución

Desde la raíz del proyecto de facturación:

```sh
host=Billing/FiscalInventory/Billing.FiscalInventory.Host
dotnet run --project "$host" -- migrate
dotnet run --project "$host" -- sync 2026-12-20
dotnet run --project "$host" -- status 2026-12-20
dotnet run --project "$host" -- report-metadata 2026-12-20 /ruta/privada/metadatos-2026-12-20.csv
dotnet run --project "$host" -- report 2026-12-20 /ruta/privada/conciliacion-2026-12-20.csv
dotnet run --project "$host" -- packages 2026-12-20 /ruta/privada/paquetes-2026-12-20
```

La fecha es el último día de emisión incluido, ya concluido en Ciudad de México. Para cerrar el ejercicio, el corte es `2026-12-31` desde el 1 de enero de 2027. El estado fiscal corresponde al momento en que el SAT procesó cada solicitud. Una cancelación posterior puede cambiarlo.

Para reanudar desde el programador se repite `sync` con **el mismo corte**. El código de salida 3 indica que el SAT sigue procesando solicitudes o que otra corrida tiene el candado. El código 0 indica cobertura completa y el 1 requiere revisar la salida y `status`. Ejecutar la primera consulta a las 03:00 hora de Ciudad de México y volver a verificar el mismo corte cada hora mientras esté pendiente permite recoger los paquetes antes de que venzan. Cambiar el corte inicia una extracción nueva y los criterios repetidos están sujetos a las cuotas del SAT. El seguimiento puntual de cancelaciones de la fase 1 conserva su propio calendario.

Para un envío cuya respuesta se perdió, `status` muestra `Submitting`. Con el folio comprobado para esos criterios, ejecutar `adopt CLAVE FOLIO-SAT` y repetir `sync`. Para un lote `Failed`, consultar su código SAT y corregir la causa antes de `retry CLAVE`. El SAT puede rechazar criterios repetidos, resultados demasiado grandes o solicitudes vencidas. Un error de consulta o un conteo inconsistente bloquean el reporte de ese corte.

## Entrada del programador

La publicación del host incluye `run-fiscal-inventory.sh` junto a su DLL. El programador necesita el runtime .NET 10, las variables de configuración anteriores y un directorio privado persistente por empresa. Ejemplo de una invocación desde el programador:

```sh
/bin/sh /opt/fiscal-inventory/run-fiscal-inventory.sh 2026-12-20 /datos/privados/alusa
```

Programar diariamente a las 03:00 en `America/Mexico_City`. Con salida 3, reanudar cada hora con **los mismos dos argumentos** hasta el cierre. Con salida 1, revisar `status` y el diagnóstico de la ejecución. Para un corte nuevo se proporciona otra fecha explícita. En el contenedor, el script publicado está en `/app/run-fiscal-inventory.sh`; se invoca con el entrypoint `/bin/sh`.

Cada invocación ejecuta `sync`. En cuanto terminan los cuatro lotes mensuales de metadatos hasta el corte, publica `metadatos-AAAA-MM-DD.csv`, incluso si queda un folio XML pendiente o con error. Cuando terminan todos los lotes exporta `paquetes-AAAA-MM-DD/` y publica `conciliacion-AAAA-MM-DD.csv`. La salida 0 confirma que las tres operaciones concluyeron. Los CSV previos se conservan si la cobertura requerida está incompleta.

## Lectura del reporte

`report-metadata` cruza IDOne con los cuatro lotes de metadatos de cada mes hasta el corte (48 para un corte de diciembre). El CSV conserva el folio y la moneda locales. Las columnas de folio y moneda del XML quedan vacías. La consola cuenta UUID por rol, duplicados, registros locales sin UUID válido y filas con observaciones. Para incorporar la evidencia de los XML al mismo corte, genera otro archivo con `report` cuando todos sus lotes estén completos.

- La clave de cruce combina el RFC del inventario, el rol y el UUID. Las filas identifican comprobantes coincidentes, exclusivos del SAT o exclusivos de IDOne en el periodo, registros locales sin UUID válido y duplicados. Cada duplicado conserva la referencia a su registro local.
- En emitidos se comparan ventas (`Sales::Invoice`) y notas de crédito o aplicaciones de anticipos (`Finance::Movement` de tipo 6 o 10). Los documentos locales sin CFDI se señalan, incluidas las aplicaciones de anticipos sin timbre. En recibidos se comparan los registros de `fiscal_vouchers`. El estado administrativo de compras no acredita cancelación fiscal.
- Los metadatos son la fuente del estado vigente o cancelado y de la fecha de cancelación. Para los emitidos se piden los XML de ambos estados. Para los recibidos cancelados el SAT entrega metadatos. Su moneda SAT queda vacía cuando falta el XML. El tipo I/E se interpreta desde la perspectiva de quien emitió el comprobante.
- La comparación muestra diferencias de RFC, tipo, importe, moneda cuando está disponible y cancelación local cuando aplica. La consulta a IDOne se ejecuta en una transacción de sólo lectura. La decisión de ajuste sobre una factura o un anticipo sigue en el flujo de facturación.

La cobertura se cierra al procesar todos los identificadores de paquete devueltos. Cuando el SAT informa un conteo positivo, éste debe coincidir con los UUID distintos del lote. El ejemplo de verificación del SAT incluye paquetes con conteo cero; en ese caso se exige evidencia legible en los paquetes y se deja el conteo informado como indeterminado.

[Consulta y recuperación de comprobantes del SAT](https://wwwmat.sat.gob.mx/consultas/42968/consulta-y-recuperacion-de-comprobantes-%28nuevo%29) · [Contrato de solicitud v1.5](https://ampocdevbuk01a.s3.us-east-1.amazonaws.com/1_WS_Solicitud_Descarga_Masiva_V1_5_VF_89183c42e9.pdf) · [Contrato de verificación v1.5](https://ampocdevbuk01a.s3.us-east-1.amazonaws.com/2_WS_Verificacion_de_Descarga_Masiva_V1_5_VF_5e53cc2bb5.pdf)
