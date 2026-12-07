# Manual de Multiple Remote Sync

*[English version](MANUAL.en.md)*

[![Donar con PayPal](https://img.shields.io/badge/Donar-PayPal-00457C?logo=paypal&logoColor=white)](https://www.paypal.com/donate/?hosted_button_id=6BPHS8S9PSWD2) Si el plugin te resulta útil, puedes apoyarlo con una [donación](https://www.paypal.com/donate/?hosted_button_id=6BPHS8S9PSWD2).

Multiple Remote Sync es un plugin de Jellyfin para mantener sincronizados **tus propios servidores
Jellyfin**: por ejemplo el de casa y el de la segunda residencia, un servidor de copia de seguridad o
uno nuevo al que te estás mudando. Compara tus bibliotecas de **películas**, **series** y **música** con las de
tu otro servidor, te enseña qué falta o qué es distinto y descarga lo que elijas mediante una cola
que trabaja en las horas que tú decidas.

La interfaz está en **español** e **inglés** y sigue el idioma de visualización configurado en
Jellyfin.

- [Instalación](#instalación)
- [Conceptos](#conceptos)
- [1. Credenciales](#1-credenciales)
- [2. Crear una sincronización](#2-crear-una-sincronización)
- [3. La tarjeta de cada sincronización](#3-la-tarjeta-de-cada-sincronización)
- [4. Ver resultados y marcar para descargar](#4-ver-resultados-y-marcar-para-descargar)
- [5. La cola de transferencias](#5-la-cola-de-transferencias)
- [Cómo se comparan los elementos](#cómo-se-comparan-los-elementos)
- [Dónde se guardan los archivos](#dónde-se-guardan-los-archivos)
- [Preguntas frecuentes](#preguntas-frecuentes)

## Instalación

Necesitas **Jellyfin 12.x** y una cuenta de administrador.

**Desde el repositorio de plugins (recomendado)**

1. *Panel de control → Plugins → Repositorios → +* y añade:
   `https://raw.githubusercontent.com/manuel-alcocer/jellyfin-plugin-multiple-remote-sync/main/manifest.json`
2. En *Catálogo*, instala **Multiple Remote Sync** y reinicia Jellyfin.

**A mano**

Descarga `multiple-remote-sync_<versión>.zip` de las
[releases](https://github.com/manuel-alcocer/jellyfin-plugin-multiple-remote-sync/releases),
descomprímelo en `<config de jellyfin>/plugins/MultipleRemoteSync_<versión>/` y reinicia Jellyfin.

El plugin aparece en el menú lateral del panel como **Multiple Remote Sync**. Instálalo en el
servidor que debe recibir el contenido; en el otro servidor no hace falta instalar nada.

> **Zona horaria:** los horarios usan la hora del servidor. La imagen Docker oficial de Jellyfin
> funciona en UTC salvo que definas `TZ` (por ejemplo `TZ=Europe/Madrid`).

## Conceptos

| Concepto | Qué es |
|---|---|
| **Credencial** | URL, usuario y contraseña de tu otro servidor Jellyfin. |
| **Sincronización** | Qué bibliotecas comparar, dónde descargar, cuándo comparar y descargar, qué diferencias interesan y con qué filtro. Puedes tener tantas como quieras mientras se diferencien en algo. |
| **Comparación** | Lee las bibliotecas de ambos lados y clasifica cada elemento. |
| **Cola** | Lista de descargas pendientes. Se descarga de una en una y solo dentro de la franja de la sincronización (o cuando tú lo fuerzas). |

## 1. Credenciales

![Credenciales](images/es/01-credentials.png)

Pulsa **+ Nueva credencial** y escribe nombre, URL del otro servidor, usuario y contraseña.
Al guardar se comprueba el inicio de sesión.

- No hace falta clave de API: se inicia sesión como un usuario normal.
- El usuario remoto necesita el permiso **Permitir la descarga de medios**.
- La contraseña se guarda en la configuración del plugin para volver a iniciar sesión si la sesión caduca.
- **Probar** comprueba de nuevo el acceso. No se puede eliminar una credencial que usa alguna sincronización.

## 2. Crear una sincronización

Pulsa **+ Nueva sincronización**. El formulario tiene seis pasos:

![Editor de sincronización](images/es/02-editor.png)

**1 · Credencial y bibliotecas**

- Elige la credencial y el **tipo** (películas, series o música).
- Marca **una o varias bibliotecas locales** y **una o varias remotas** de ese tipo. Se juntan todas
  las de cada lado y se comparan entre sí:
  - lo que tengas en *cualquiera* de tus bibliotecas locales cuenta como «ya lo tengo»;
  - si algo está en varias bibliotecas remotas se propone **una sola vez**, con la mejor copia.
- El nombre es opcional; si lo dejas vacío se genera a partir de las bibliotecas.

**2 · Dónde descargar**

- **En la biblioteca**: lo que falta se descarga en la carpeta de biblioteca que elijas, y lo
  «Diferente» o «Igual» **reemplaza** tu archivo local (opcionalmente guardando el viejo como `.bak`).
- **En otra carpeta**: todo se descarga ahí y tu biblioteca no se toca. Al pulsar el campo se abre
  un selector de carpetas del servidor:

![Selector de carpetas](images/es/03-folder-picker.png)

  - **Sugerencias**: `/media`, las carpetas de tus bibliotecas y las carpetas alternativas que ya usas.
  - Pulsa una carpeta para entrar y **⬆** para subir. También puedes escribir una ruta y pulsar Enter.
  - **Crear** hace una carpeta nueva dentro de la actual.
  - **Usar esta carpeta** comprueba que Jellyfin puede escribir ahí antes de aceptarla.

**3 · Horarios**

- **Comparación**: días y hora a la que se compara automáticamente (se puede desactivar).
- **Descargas**: días y franja *desde–hasta*. Si «hasta» es anterior a «desde», la franja acaba al día
  siguiente (por ejemplo, 23:00–06:00).

**4 · Tipo de diferencias** que te interesan (**Todos** marca o desmarca todos):

| Tipo | Significado |
|---|---|
| Solo en remoto | No lo tienes. |
| Diferentes | Lo tienes, pero el archivo es distinto (resolución, códec, bitrate, tamaño…). |
| En carpeta alternativa | Ya está descargado en una carpeta que no es de la biblioteca. |
| Iguales | Lo tienes idéntico. |
| Solo en local | Solo lo tienes tú (solo consulta, no se descarga nada). |

Los tipos que marques son las pestañas que ves en **Ver**, lo que cuenta la tarjeta de la
sincronización y lo que encola *Encolar automáticamente*. Lo que no marques ni se muestra ni se descarga.

**5 · Filtro**: texto (título, serie, artista, álbum, archivo), rango de años, resolución mínima (películas y series),
solo sin pérdida (música) y, en «Diferentes», solo si el remoto es mejor.

**6 · Aceptar**: si marcas *Encolar automáticamente*, tras cada comparación se encola todo lo que
cumpla tipo y filtro. Si no, eliges tú en **Ver** qué descargar.

Al guardar una sincronización nueva se lanza la primera comparación.

## 3. La tarjeta de cada sincronización

![Tarjeta de sincronización](images/es/04-sync-card.png)

Cada sincronización muestra su resumen (credencial, destino, próximos horarios, tipos, filtro,
resultado de la última comparación y elementos en cola) y estos botones:

| Botón | Acción |
|---|---|
| **Comparar ahora** | Lanza la comparación sin esperar al horario. |
| **Descargar ahora** | Descarga ya lo que esta sincronización tiene en cola, sin esperar a la franja. |
| **Ver** | Abre el resultado de la última comparación. |
| **Editar** | Cambia cualquier parámetro. |
| **Eliminar** | Pide confirmación con un segundo clic; quita también lo que tenga en cola. |

## 4. Ver resultados y marcar para descargar

Arriba están las **pestañas** con cada tipo de diferencia y su número de elementos, la barra de
letras **Todo # A … Z** y un buscador.

- Sin letra pulsada se ve todo, en páginas de 100. Pulsando una letra solo se ve lo que empieza por
  ella (los acentos no cuentan; números y símbolos van en `#`). Las letras sin elementos aparecen apagadas.
- Cada elemento tiene enlaces **↗ Local** y **↗ Remoto** que abren su ficha en otra pestaña, para
  revisarlo antes de marcarlo.
- **Detalle** muestra la lista como tabla, con la información técnica de las dos copias; **Mosaico**
  muestra una cuadrícula de carteles y portadas (de tu servidor o, si no lo tienes, del otro). Pulsa
  una imagen para marcarla. El navegador recuerda lo que elijas.

![Vista en mosaico](images/es/09-view-mosaic.png)

- Marca lo que quieras y pulsa **Marcar para descargar**. Lo marcado se mantiene aunque cambies de
  página, de letra o de modo; el botón indica cuántos elementos llevas marcados en la pestaña.

### Música: álbumes, artistas o canciones

En las sincronizaciones de música, **Ver por** permite elegir cómo agrupar (por defecto **Álbumes**):

![Vista por álbumes](images/es/05-view-albums.png)

- **Álbumes**: una fila por álbum con artista, año, número de canciones y resumen de calidad. Marcar
  el álbum marca todas sus canciones; con **▸** se despliega para marcar o desmarcar canciones
  sueltas. Si solo hay algunas marcadas, la casilla del álbum queda a medias.
- **Artistas**: una fila por artista que se despliega en sus álbumes, y cada álbum en sus canciones.

![Vista por artistas](images/es/06-view-artists.png)

- **Canciones**: la lista completa de canciones, una por fila.

![Vista por canciones](images/es/07-view-songs.png)

En *Álbumes* la letra es la del nombre del álbum; en *Artistas* y *Canciones*, la del artista.

### Series: series, temporadas o episodios

Las sincronizaciones de series funcionan igual, con **Ver por** **Series** (por defecto), **Temporadas**
o **Episodios**: marca una serie entera, despliégala en sus temporadas y cada temporada en sus
episodios (se muestran como `S01E02 · Título`). La letra es siempre la del nombre de la serie. En
*Mosaico*, series y temporadas muestran su cartel, y los episodios su imagen.

![Vista por series](images/es/10-view-series.png)

![Temporadas en mosaico](images/es/11-view-seasons.png)

## 5. La cola de transferencias

![Cola](images/es/08-queue.png)

- La cabecera indica cuántos elementos hay en cola y cuánto queda por descargar, en GiB.
- Se descarga **un elemento cada vez**. Lo encolado por una sincronización espera a su franja
  (*Esperando franja*).
- Por elemento: **▲ ▼** para reordenar, **Ejecutar ahora** (ignora la franja), **Cancelar**,
  **Reintentar** (si falló) y **Quitar**.
- Generales: **Pausar/Reanudar**, **Ejecutar toda la cola ahora** y **Limpiar terminados**.
- *Al reemplazar, conservar el archivo antiguo como .bak*: guarda el archivo que se sustituye.
- *Escanear las bibliotecas cuando la cola termine*: Jellyfin detecta lo descargado al acabar.
- **Carpetas alternativas**: las carpetas de destino «otra carpeta» se recuerdan y se revisan al
  comparar (por nombre y tamaño de archivo). Lo que haya en ellas sale como *En carpeta alternativa*
  y no se vuelve a descargar automáticamente. La ✕ deja de tenerla en cuenta.

La cola se guarda en disco y sobrevive a los reinicios. Mientras se descarga, el archivo se escribe
como `*.rcpart` y se mueve a su sitio al terminar.

## Cómo se comparan los elementos

- **Películas**: por id de TMDb, luego IMDb y, si no hay, por título + año.
- **Series**: por id del episodio en TVDb, TMDb o IMDb, luego por serie (por su id de TVDb, TMDb o IMDb,
  o por nombre) + temporada + número de episodio y, por último, por serie + temporada + título del episodio.
- **Música**: por id de MusicBrainz (pista o grabación), luego por artista del álbum + álbum + disco +
  número de pista y, por último, por artista del álbum + álbum + título.
- Si coinciden pero cambia resolución, códec, bitrate, contenedor o tamaño, salen como **Diferentes**.
  Se marca **Remoto mejor** cuando el remoto tiene más resolución, más bitrate o es sin pérdida frente
  a un archivo con pérdida.

## Dónde se guardan los archivos

- Películas: `<carpeta>/<carpeta de la película en el remoto, o «Nombre (Año)»>/<nombre del archivo remoto>`
- Series: `<carpeta>/<carpeta de la serie en el remoto>/<carpeta de la temporada en el remoto>/<nombre del archivo remoto>`,
  o `<carpeta>/<Serie>/Season NN/<nombre del archivo remoto>` si la ruta remota no las muestra.
- Música: `<carpeta>/<Artista del álbum>/<Álbum>/<nombre del archivo remoto>`

## Preguntas frecuentes

**Las descargas no empiezan.** Mira si la cola está en pausa, si el elemento está *Esperando franja*
(usa *Ejecutar ahora* o *Descargar ahora*) y si la hora del servidor es la que esperas (`TZ`).

**Error de permisos al descargar.** El usuario con el que se ejecuta Jellyfin debe poder escribir en
la carpeta de destino. El selector de carpetas lo comprueba antes de aceptarla.

**¿Cómo cambio el idioma?** El plugin usa el idioma de visualización de tu usuario de Jellyfin
(*Ajustes → Visualización → Idioma de visualización*). Las variantes de español muestran la
interfaz en español; cualquier otro idioma, en inglés.

**«Ya existe una sincronización idéntica».** Dos sincronizaciones deben diferenciarse en algo
(bibliotecas, destino, horarios, tipos o filtro). El nombre no cuenta.

**Seguridad.** La API del plugin solo la pueden usar administradores. Las contraseñas remotas se
guardan en el XML de configuración del plugin; protege la carpeta de configuración de Jellyfin.
