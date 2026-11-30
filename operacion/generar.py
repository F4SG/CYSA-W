"""Propuestas asincrónicas del banco y escenarios de laboratorio por consola."""

import argparse
import logging
from datetime import datetime, timedelta, timezone
from uuid import NAMESPACE_URL, uuid4, uuid5

from .planes import ACCESOS, proponer, referencia, validar
from .reproduccion import carpeta_propuesta
from .sqlserver import configuracion_aprobada

log = logging.getLogger('cysa.planificador')
VENTANA = 300


def demanda_prueba(demanda, minutos):
    """Convierte los volúmenes por acceso en una demanda reproducible del banco."""
    inicio = datetime(2026, 11, 20, tzinfo=timezone.utc)
    fin = inicio + timedelta(minutes=minutos)
    filas = [
        dict(interseccion='DEMO_INT_01', acceso=acceso, carril=acceso + '_0',
             clase='auto', cantidad=cantidad, inicio=inicio, fin=fin, prueba=True)
        for acceso, cantidad in demanda.items()
    ]
    return filas, dict(autos_por_acceso=demanda, desde=inicio.isoformat(),
                       hasta=fin.isoformat(), prueba=True)


def demanda_demo():
    return demanda_prueba({acceso: 60 for acceso in ACCESOS}, 10)


def guardar_evaluacion(store, identificador, candidato, filas, origen, usuario, *, reproduccion=None):
    from .simular import evaluar

    validacion = evaluar(filas, candidato, reproduccion=reproduccion)
    return store.guardar(identificador, candidato, validacion, origen, usuario)


def generar_manual(store, verdes, usuario):
    """Compara tiempos manuales con el plan fijo usando la demanda de laboratorio."""
    identificador = uuid4()
    candidato = {**referencia(), 'plan_id': 'MAN_' + identificador.hex,
                 'modo': 'manual', 'metodo': 'Manual', 'verdes': verdes}
    validar(candidato)
    filas, origen = demanda_demo()
    return guardar_evaluacion(store, identificador, candidato, filas,
                              dict(origen, fuente='simulacion-manual'), usuario)


def generar_propuesta(store, usuario, desde, hasta):
    if desde is not None and hasta is not None:
        plan = generar(store, desde, hasta, usuario=usuario)
        if plan is None:
            raise ValueError('No hay conteos de prueba en el intervalo. Elige otro intervalo o usa la demanda de práctica.')
        return plan
    if desde is not None or hasta is not None:
        raise ValueError('Indica el inicio y el fin del intervalo.')

    identificador = uuid4()
    filas, origen = demanda_demo()
    candidato = proponer(filas, configuracion=configuracion_aprobada())
    candidato['plan_id'] = 'OP_' + identificador.hex
    return guardar_evaluacion(store, identificador, candidato, filas,
                              dict(origen, fuente='propuesta-webster-practica'), usuario)


def evaluar_propuesta(store, usuario, nombre, demanda, minutos, verdes, primero):
    if not 0 < sum(demanda.values()) <= 3000:
        raise ValueError('La demanda total debe ser de 1 a 3000 autos.')

    identificador = uuid4()
    candidato = {**referencia(), 'plan_id': 'PROP_' + identificador.hex,
                 'modo': 'propuesta', 'metodo': 'Definido en panel', 'nombre': nombre,
                 'verdes': verdes, 'primero': primero}
    configuracion = configuracion_aprobada()
    if configuracion:
        candidato.update(tiempos=configuracion['tiempos'], configuracion_id=configuracion['id'],
                         configuracion_version=configuracion['version'])
    validar(candidato)
    filas, origen = demanda_prueba(demanda, minutos)
    return guardar_evaluacion(store, identificador, candidato, filas,
                              dict(origen, fuente='propuesta-panel'), usuario,
                              reproduccion=carpeta_propuesta(identificador))


def generar(store, desde, hasta, *, identificador=None, usuario=None):
    if desde.tzinfo is None or hasta.tzinfo is None or not timedelta(0) < hasta - desde <= timedelta(hours=1):
        raise ValueError('Usa un intervalo con zona horaria de hasta una hora')
    id_plan = identificador or uuid4()
    if identificador and (guardado := store.obtener(id_plan)):
        return guardado
    filas = store.counts(desde, hasta, 'DEMO_INT_01', None, True, 1000, 0)
    cantidad = sum(x['cantidad'] for x in filas)
    if not cantidad:
        return None
    if len(filas) >= 1000 or cantidad > 3000:
        raise ValueError('Demanda demasiado grande para el banco; acorta el intervalo')
    candidato = proponer(filas, configuracion=configuracion_aprobada())
    candidato['plan_id'] = 'OP_' + id_plan.hex
    origen = dict(desde=desde.isoformat(), hasta=hasta.isoformat(),
                  mensajes=[str(x['mensaje_id']) for x in filas])
    actor = usuario or ('servicio-planificador' if identificador else 'consola-banco')
    return guardar_evaluacion(store, id_plan, candidato, filas, origen, actor)


def planificar(store, stop):
    procesada = None
    while not stop.wait(15):
        timestamp = int(datetime.now(timezone.utc).timestamp()) - 30
        ventana = timestamp // VENTANA * VENTANA
        if ventana == procesada:
            continue
        hasta = datetime.fromtimestamp(ventana, timezone.utc)
        desde = hasta - timedelta(seconds=VENTANA)
        identificador = uuid5(NAMESPACE_URL, f'cysa:DEMO_INT_01:webster:{ventana}')
        try:
            if generar(store, desde, hasta, identificador=identificador) is None:
                continue
        except ValueError as error:
            log.warning('Ventana de propuesta descartada: %s', error)
        except Exception:
            log.exception('No se pudo evaluar la ventana de conteos; se reintentará')
            continue
        procesada = ventana


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('desde', type=datetime.fromisoformat)
    parser.add_argument('hasta', type=datetime.fromisoformat)
    args = parser.parse_args()
    from .entorno import cargar
    from .almacen import Almacen
    cargar()
    store = Almacen()
    store.ready()
    try:
        plan = generar(store, args.desde, args.hasta)
    except ValueError as error:
        parser.error(str(error))
    if plan is None:
        parser.error('No hay conteos de prueba en el intervalo')
    print(plan['documento']['plan_id'], plan['estado'])


if __name__ == '__main__':
    main()
