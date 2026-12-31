using DV.LocoRestoration;
using DV.ThingTypes;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenDispatcher
{
    public class CarData
    {
        public readonly string guid;
        public readonly float length;
        public readonly World.LatLon latlon;
        public readonly float rotation;
        public readonly string? jobId;
        public readonly string? destinationYardId;
        public readonly TrainCarType carType;
        /// <summary>Put away by Persistent Jobs until the driver is near. It isn't in the world right now.</summary>
        public readonly bool stored;

        protected CarData(string guid, float length, World.LatLon latlon, float rotation, string? jobId, string? destinationYardId, TrainCarType carType, bool stored = false)
        {
            this.stored = stored;
            this.guid = guid;
            this.latlon = latlon;
            this.rotation = rotation;
            this.length = length;
            this.jobId = jobId;
            this.destinationYardId = destinationYardId;
            this.carType = carType;
        }

        public static CarData From(TrainCar trainCar)
        {
            if (LocoControl.CanBeControlled(trainCar))
                return new ControllableLocoData(trainCar);

            return new CarData(
                trainCar.CarGUID,
                trainCar.InterCouplerDistance,
                latlon: new World.Position(trainCar.transform.TransformPoint(trainCar.Bounds.center) - WorldMover.currentMove).ToLatLon(),
                rotation: trainCar.transform.eulerAngles.y,
                jobId: JobData.JobIdForCar(trainCar),
                destinationYardId: JobData.JobForCar(trainCar)?.chainData?.chainDestinationYardId,
                carType: trainCar.carType);
        }

        private static CarData From(StoredCars.Car car) => new CarData(
            car.guid, car.length, new World.Position(car.x, car.z).ToLatLon(), car.rotation,
            jobId: null, destinationYardId: null, carType: (TrainCarType)car.type, stored: true);

        public virtual JObject ToJson()
        {
            var json = new JObject(
                new JProperty("guid", guid),
                new JProperty("length", (int)length),
                new JProperty("position", latlon.ToJson()),
                new JProperty("rotation", Math.Round(rotation, 2))
            );
            if (stored) json.Add("stored", true);
            return json;
        }

        public static JObject GetAllCarDataJson(bool withLocomotives)
        {
            return JObject.FromObject(
                GetAllCarData(withLocomotives).ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToJson()));
        }

        public static JObject? GetCarGuidDataJson(string guid)
        {
            var (carId, carData) = Updater.RunOnMainThread(() =>
            {
                var car = TrainCarRegistry.Instance.GetTrainCarByCarGuid(guid);
                if (car == null || !ShouldReturnTrainCar(car, true))
                    return default;
                return (car.ID, From(car));
            }).Result;
            if (carId == default)
                return null;
            var obj = carData.ToJson();
            obj.Add("id", carId);
            return obj;
        }

        public static Dictionary<string, CarData> GetAllCarData(bool? withLocomotives)
        {
            return Updater.RunOnMainThread(() =>
            {
                var cars = TrainCarRegistry.Instance
                    .logicCarToTrainCar
                    .Values
                    .Where(car => ShouldReturnTrainCar(car, withLocomotives))
                    .ToDictionary(car => car.ID, car => From(car));
                foreach (var car in StoredCars.Read())
                {
                    // While a car is being put away or brought back it can be in both places; the real one wins.
                    if (!cars.ContainsKey(car.id)) cars.Add(car.id, From(car));
                }
                return cars;
            }).Result;
        }

        public static Dictionary<string, JObject> GetTrainsetData(int id)
        {
            return Updater.RunOnMainThread(() =>
            {
                var trainset = Trainset.allSets.Find(set => set.id == id);
                if (trainset == null)
                    return new Dictionary<string, JObject>();
                return trainset.cars
                    .Where(car => ShouldReturnTrainCar(car, true))
                    .ToDictionary(car => car.ID, car => From(car).ToJson());
            }).Result;
        }

        public static JObject GetTrainsetDataJson(int id)
        {
            return JObject.FromObject(GetTrainsetData(id));
        }

        public static bool ShouldReturnTrainCar(TrainCar trainCar, bool? withLocomotives)
        {
            if(!(withLocomotives ?? false) && trainCar.IsLoco) return false;
            if (Main.settings.showUndiscoveredLocomotives)
                return true;
            var state = LocoRestorationController.GetForTrainCar(trainCar)?.State;
            return !state.HasValue
                || state.Value >= LocoRestorationController.RestorationState.S3_RerailedCars;
        }
    }

    public class ControllableLocoData : CarData
    {
        public readonly bool canCouple;
        public readonly bool isSlipping;
        public readonly int carsInFront;
        public readonly int carsInRear;
        public readonly float brakePipe;
        public readonly float forwardSpeed;
        public readonly float independentBrake;
        public readonly float reverser;
        public readonly float throttle;
        public readonly float trainBrake;

        public ControllableLocoData(TrainCar trainCar)
        : base(
            trainCar.CarGUID,
            trainCar.InterCouplerDistance,
            latlon: new World.Position(trainCar.transform.TransformPoint(trainCar.Bounds.center) - WorldMover.currentMove).ToLatLon(),
            rotation: trainCar.transform.eulerAngles.y,
            jobId: JobData.JobIdForCar(trainCar),
            destinationYardId: JobData.JobForCar(trainCar)?.chainData?.chainDestinationYardId,
            carType: trainCar.carType)
        {
            ILocomotiveRemoteControl controller = trainCar.GetComponent<ILocomotiveRemoteControl>();
            canCouple = controller.IsCouplerInRange(ExternalCouplingHandler.COUPLING_RANGE);
            isSlipping = controller.IsWheelslipping();
            carsInFront = controller.GetNumberOfCarsInFront();
            carsInRear = controller.GetNumberOfCarsInRear();
            forwardSpeed = trainCar.GetForwardSpeed();
            independentBrake = controller.GetTargetIndependentBrake();
            trainBrake = controller.GetTargetBrake();
            reverser = controller.GetReverserValue();
            throttle = controller.GetTargetThrottle();
            brakePipe = trainCar.brakeSystem.brakePipePressure;
        }

        override public JObject ToJson()
        {
            var carObj = base.ToJson();
            carObj.Add("canBeControlled", true);
            carObj.Add("canCouple", canCouple);
            carObj.Add("isSlipping", isSlipping);
            carObj.Add("carsInFront", carsInFront);
            carObj.Add("carsInRear", carsInRear);
            carObj.Add("forwardSpeed", forwardSpeed * 60 * 60 / 1000);
            carObj.Add("reverser", reverser);
            carObj.Add("independentBrake", independentBrake);
            carObj.Add("trainBrake", trainBrake);
            carObj.Add("throttle", throttle);
            carObj.Add("brakePipe", brakePipe);
            return carObj;
        }
    }
}
