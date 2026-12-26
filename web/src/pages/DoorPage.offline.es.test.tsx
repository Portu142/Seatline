// @vitest-environment jsdom
import { vi } from 'vitest'

vi.mock('../i18n', async (importOriginal) => {
  const { es } = await import('../i18n/es')
  return { ...(await importOriginal<typeof import('../i18n')>()), language: 'es', locale: 'es-ES', t: es }
})
const camera = vi.hoisted(() => ({ read: (_code: string, _at: number): void => {} }))
vi.mock('../components/QrScanner', () => ({
  QrScanner: ({ onCode }: { onCode: typeof camera.read }) => {
    camera.read = onCode
    return null
  },
}))
vi.mock('../lib/useOccupancyUpdates', () => ({ useOccupancyUpdates: () => {} }))

const { describeOfflineDoor } = await import('./doorTestKit')

describeOfflineDoor(
  {
    codeField: 'o escribe el código',
    check: 'Comprobar',
    valid: 'Válida',
    used: 'Ya usada',
    usedDetail: 'Entró a las 19:42, la validó Sara',
    cancelled: 'Entrada anulada',
    tooEarly: 'Aún no se puede entrar',
    forged: 'Este código no es una entrada de Seatline.',
    proof: 'Reduced: pide la acreditación',
    counter: (inside) => `${inside} de 3 dentro`,
    ready: 'Preparado para trabajar sin conexión.',
    listOf: 'Lista de las 19:42.',
    preparing: 'Preparando este móvil para trabajar sin conexión…',
    notReady: 'Aún no puede trabajar sin conexión. Falta: la lista de hoy.',
    notSaved: 'Aún no puede trabajar sin conexión. Falta: esta página y el lector de la cámara.',
    noReader: 'Aún no puede trabajar sin conexión. Falta: el lector de la cámara.',
    offline: 'Sin conexión: decide este móvil.',
    offlineWithoutList: 'Sin conexión. Este móvil no tiene la lista de hoy y no puede comprobar entradas.',
    offlineWithoutStore: 'Sin conexión. Este móvil no puede guardar datos ni comprobar entradas.',
    cannotSave: 'Este móvil no puede guardar datos. Si se va la conexión, no podrá comprobar entradas.',
    looking: 'Buscando conexión…',
    returning: 'Hay conexión. Decide este móvil hasta que se envíe todo.',
    unsent: 'Aún no se ha podido enviar todo. Este móvil lo volverá a intentar.',
    waiting: '2 entradas validadas, pendientes de enviar.',
    waitingBySara: '2 entradas validadas por Sara, pendientes de enviar.',
    waitingByBoth: '2 entradas validadas por Marcos y Sara, pendientes de enviar.',
    allSent: 'Todo enviado.',
    send: 'Enviar',
    sending: 'Enviando…',
    notInList: 'No está en la lista de este móvil',
    notInListWhy:
      'Puede ser de otro día, haberse comprado después de las 19:42 o no ser válida. Que la miren en taquilla.',
    errorWithoutList:
      'No se ha podido comprobar la entrada. No se ha podido conectar con Seatline. Comprueba tu conexión y vuelve a probar. Este móvil no tiene la lista de hoy.',
    errorNotSaved:
      'No se ha podido comprobar la entrada. Este móvil no ha podido guardarla. No dejes pasar todavía: vuelve a escanearla.',
    screeningGone: 'Esta sesión ya no existe o se ha cancelado. Elige otra.',
    tooMany: 'No se ha podido comprobar la entrada. Demasiadas peticiones. Espera un minuto y vuelve a probar.',
    conflictHeading: '3 entradas por revisar',
    conflictButton: '3 por revisar',
    conflicts: [
      'Ha entrado dos vecesDune · Fila A · Butaca 1La validó Marcos a las 19:40 y Sara a las 19:42.',
      'Ha entrado y estaba anuladaDune · Fila A · Butaca 2La validó Sara a las 19:42.',
      'No ha quedado registradaFilm of screening-evening · Fila A · Butaca 4La validó Sara a las 19:42.Seatline no tiene esta entrada para esta sesión.',
    ],
    close: 'Entendido',
    signOut: 'Cerrar sesión',
    signOutTitle: '¿Cerrar sesión?',
    signOutBody:
      'Quedan 2 entradas validadas por enviar.Si cierras sesión, se quedan en este móvil y se enviarán cuando alguien inicie sesión en él y abra Puerta.',
    stay: 'Seguir aquí',
  },
  camera,
)
